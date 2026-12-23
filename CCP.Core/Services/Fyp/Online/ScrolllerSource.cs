using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Services.Fyp.Online;

/// <summary>
/// Scrolller (scrolller.com) as a For You feed source: a Reddit media aggregator with an
/// unofficial GraphQL API. Everything here was live-verified 2026-08-10:
///
///   * Endpoint is <c>POST https://api.scrolller.com/admin</c> with a JSON body of
///     <c>{query, variables, authorization:null}</c> (the /api/v2/graphql path serves the
///     website shell now; gallery-dl's extractor is the reference client).
///   * <c>SubredditQuery</c> alone both resolves a subreddit AND paginates its media via
///     <c>children.iterator</c> — the separate children query's input schema has drifted,
///     so we never use it. <c>sortBy: RANDOM</c> + iterator gives non-overlapping pages.
///   * <c>mediaSources</c> mixes real video (webm/mp4), a <c>_thumb</c> webm and webp/jpg
///     stills; the video pick is "largest non-thumb webm/mp4". CDN hotlinks with no Referer
///     (HTTP 206, range OK) and webm is Chromium-native, so entries play as-is.
///
/// Stills (added 2026-08-12 for the app-wide remote-media work) come from the third
/// <c>PICTURE</c> filter and map to <c>Type = "image"</c> entries, picked by the same
/// largest-under-the-cap rule. Video entries additionally carry a
/// <see cref="FypAssetManifest.Entry.PosterUrl"/> lifted from the stills in the same post.
/// <see cref="FeedMediaKind.GifStill"/> consumers (flash images) instead ask the
/// <c>GIF</c> filter — the web feed's exact GalleryFilter for "GIFs" — and take each
/// post's still poster as an image entry (owner decision 2026-08-12).
///
/// REMOTE STILLS ARE STATIC, FULL STOP (live-verified 2026-08-12, planning Appendix A).
/// The <c>GIF</c> filter is a misnomer for "animated content" — it returns webm/mp4
/// renditions plus static webp/jpg posters and ZERO <c>.gif</c> across three subreddits;
/// six of those webp posters were byte-checked and are plain VP8 with no <c>ANIM</c> chunk.
/// Real <c>.gif</c> shows up only incidentally under <c>PICTURE</c> and far too thinly to
/// pool. Don't write anything here that hopes a remote still will animate.
///
/// Runs entirely on the user's device (see <see cref="IFeedSource"/>'s bright line) and
/// mirrors gallery-dl's politeness: one request per second, modest page sizes.
/// </summary>
internal sealed class ScrolllerSource : IFeedSource
{
    public string Id => "scrolller";
    private readonly bool _nonExplicitOnly;
    private readonly int _pageLimit;
    private readonly bool _preferTop;
    public ScrolllerSource(bool nonExplicitOnly = false, int pageLimit = PageLimit, bool preferTop = false)
    {
        _nonExplicitOnly = nonExplicitOnly;
        _preferTop = preferTop;
        _pageLimit = Math.Clamp(pageLimit, 1, PageLimit);
    }

    private const string Endpoint = "https://api.scrolller.com/admin";
    private const int PageLimit = 30;
    /// <summary>Posts never shown anywhere, by Scrolller id: two chat screenshots in which a stranger asks for a child.
    /// They stay listed even after Scrolller has taken them down.</summary>
    internal static readonly System.Collections.Generic.HashSet<long> HiddenPosts = new() { 5826098, 55463907 };
    private const int NullStrikesBeforeDead = 3;   // a null answer is a bad minute until it repeats
    private const int MaxSourceWidth = 1920;          // don't stream 4K into a feed tile
    // Clips cap at 720p by the SHORT side (portrait and landscape alike). Scrolller's
    // bandwidth, not ours: they asked (2026-10-16). HD posts usually carry only 1080p +
    // 480p, so in practice an HD clip now plays its 480p rendition. The server can lower it
    // further (GET /config/scrolller, ScrolllerPolicy), never raise it.
    private static int MaxClipShortSide => ScrolllerPolicy.MaxClipShortSide;
    private const int MaxPosterWidth = 960;           // a poster is a placeholder, not the media
    private const int MaxSmallClipWidth = 640;        // Entry.SmallUrl: a card-sized clip (the web port's cap)
    private const int MaxSmallStillWidth = 1280;      // Entry.SmallUrl: a card-sized still (idem)
    private static readonly TimeSpan MinRequestGap = TimeSpan.FromSeconds(1.1);

    // Field subset of the reference SubredditQuery — GraphQL lets us ask for less.
    private const string SubredditQuery = @"
query SubredditQuery($url: String!, $iterator: String, $sortBy: GallerySortBy, $filter: GalleryFilter, $limit: Int!) {
    getSubreddit(data: {url: $url, iterator: $iterator, filter: $filter, limit: $limit, sortBy: $sortBy}) {
        id url title isNsfw videoCount
        children {
            iterator
            items { id title subredditTitle isNsfw hasAudio mediaSources { url width height isOptimized } }
        }
    }
}";

    private static readonly HttpClient Http = CreateClient();
    private static readonly SemaphoreSlim RequestGate = new(1, 1);
    private static DateTime _lastRequestUtc = DateTime.MinValue;
    // RequestGate protects these along with the HTTP cooldown.
    private static string? _firstNullUrl;
    private static DateTime _lastNullUtc;
    private static bool _multipleNulls;
    private static int _consecutiveOutageFailures;
    private static long _outageUntilTicks;

    /// <summary>Source-wide outage backoff ladder (seconds) after 2+ consecutive 5xx/429/transport failures.</summary>
    internal static readonly int[] OutageBackoffSeconds = { 30, 60, 120, 300 };

    /// <summary>Test seams for deterministic outage backoff unit tests.</summary>
    internal static Func<DateTime> UtcNow = () => DateTime.UtcNow;
    internal static Func<string, CancellationToken, Task<HttpResponseMessage>>? SendGraphQlOverride;
    internal static bool SkipMinRequestGapForTests;

    internal static DateTime OutageUntilUtc => new(Volatile.Read(ref _outageUntilTicks), DateTimeKind.Utc);
    internal static int ConsecutiveOutageFailures => Volatile.Read(ref _consecutiveOutageFailures);

    internal static void ResetOutageStateForTests()
    {
        Volatile.Write(ref _consecutiveOutageFailures, 0);
        Volatile.Write(ref _outageUntilTicks, 0);
        _lastRequestUtc = DateTime.MinValue;
        _firstNullUrl = null;
        _multipleNulls = false;
    }

    private static bool IsOutageStatus(int statusCode) => statusCode >= 500 || statusCode == 429;

    private static void NoteOutageFailure(DateTime now, string reason)
    {
        int failures = ++_consecutiveOutageFailures;
        if (failures < 2) return;
        int idx = Math.Min(failures - 2, OutageBackoffSeconds.Length - 1);
        int secs = OutageBackoffSeconds[idx];
        Volatile.Write(ref _outageUntilTicks, now.AddSeconds(secs).Ticks);
        Serilog.Log.Warning("[FYP online] scrolller API unavailable ({Reason}); backing off {Secs}s", reason, secs);
    }

    private static void NoteOutageRecovered()
    {
        if (_consecutiveOutageFailures >= 2)
            Serilog.Log.Information("[FYP online] scrolller API recovered after {N} outage failures", _consecutiveOutageFailures);
        Volatile.Write(ref _consecutiveOutageFailures, 0);
        Volatile.Write(ref _outageUntilTicks, 0);
        _firstNullUrl = null;
        _multipleNulls = false;
    }

    /// <summary>The app says who it is to Scrolller: no browser user-agent, no scrolller.com
    /// Origin or Referer (owner, 2026-10-17; Scrolller had noticed the app posing as their own
    /// site). Probed the same day: the API answers 200 and the CDN 206 with this alone.</summary>
    internal static string HonestUserAgent =>   // read per use: the head seeds the version at startup
        $"ConditioningControlPanel/{CoreReleaseContent.AppVersion} (+https://cclabs.app)";

    internal static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", HonestUserAgent);
        return c;
    }

    public async Task<FeedPage?> FetchPageAsync(FeedChannelState channel, FeedMediaKind kind, CancellationToken ct)
    {
        var filter = ChooseFilter(channel, kind);
        if (filter == null) return new FeedPage();   // every filter this kind could use is retired

        var variables = new JObject
        {
            ["url"] = "/r/" + channel.Name,
            ["iterator"] = channel.Iterator != null ? channel.Iterator : JValue.CreateNull(),
            ["sortBy"] = _nonExplicitOnly || _preferTop ? "TOP" : "RANDOM",
            ["filter"] = filter,
            ["limit"] = _pageLimit,
        };

        var data = await RequestGraphQlAsync(SubredditQuery, variables, ct, feed: true).ConfigureAwait(false);
        if (data == null) return null;

        var sub = data["getSubreddit"];
        if (sub == null || sub.Type == JTokenType.Null)
        {
            // A null getSubreddit is a bad minute first and a missing sub only once it keeps
            // saying so: on 2026-09-06 the API answered null to EVERY request for over a
            // minute, r/EroticHypnosis and r/sissyhypno included, and a feed warming up in
            // that window used to lose every channel until restart.
            //
            // Mid-walk we already hold an iterator, so the sub demonstrably exists: the null is
            // a bad minute and nothing else. Hand back the transport-failure answer without a
            // strike (the iterator is proof enough), leaving the cursor untouched, so the
            // channel cools on the usual ladder and resumes the same walk on the next try.
            if (channel.Iterator != null)
            {
                Serilog.Log.Debug("[FYP online] r/{Sub}: null answer mid-walk, retrying", channel.Name);
                return null;
            }

            // First page: count a strike and hand back the transport-failure answer, so the
            // caller's own backoff ladder cools the channel and brings it back by itself.
            if (++channel.NullStrikes < NullStrikesBeforeDead)
            {
                Serilog.Log.Debug("[FYP online] r/{Sub}: null answer, strike {N}/{Max}",
                    channel.Name, channel.NullStrikes, NullStrikesBeforeDead);
                return null;
            }

            // Three in a row across three cooldowns: the sub really isn't on scrolller.
            channel.Dead = true;
            Log.Information("[FYP online] r/{Sub} does not resolve on scrolller — channel retired", channel.Name);
            return new FeedPage();
        }

        if (_nonExplicitOnly && (bool?)sub["isNsfw"] != false) return new FeedPage();

        var items = sub["children"]?["items"] as JArray;
        var iterator = (string?)sub["children"]?["iterator"];
        var entries = new List<FypAssetManifest.Entry>();
        // GifStill consumers ask the GIF filter but can only RENDER a still, so their
        // pages map to image entries (the post's poster) instead of video entries. GifClip
        // asks the same filter and takes the other half of the post, so it is NOT in this test.
        bool stills = filter == "PICTURE" || kind == FeedMediaKind.GifStill;
        if (items != null)
        {
            foreach (var item in items)
            {
                if (_nonExplicitOnly && (bool?)item["isNsfw"] != false) continue;
                var e = MapItem(item, channel.Name, stills, filter);
                if (e != null) entries.Add(e);
            }
        }

        if (entries.Count == 0)
        {
            if (filter == "GIF" && ++channel.EmptyGifPages >= 2) channel.GifFilterDead = true;
            if (filter == "VIDEO" && ++channel.EmptyVideoPages >= 2) channel.VideoFilterDead = true;
            if (filter == "PICTURE" && ++channel.EmptyPicturePages >= 2) channel.PictureFilterDead = true;
        }

        return new FeedPage { Entries = entries, NextIterator = iterator };
    }

    /// <summary>
    /// Existence + size check for one subreddit, using the SAME query the fetch path uses so a
    /// name that probes green cannot fail to resolve a second later. <c>limit:1</c> because the
    /// items are thrown away, only <c>videoCount</c> and "did getSubreddit come back null"
    /// matter. A null <c>getSubreddit</c> is asked again once before it is believed, because a
    /// null is a bad minute far more often than a missing sub (2026-09-06: over a minute of
    /// nulls for subs that exist). A second null is not an error either: it is the API saying
    /// "no such sub", and the picker must show that as a soft "not found", never as "we are
    /// offline".
    /// </summary>
    public async Task<SubProbe> ProbeSubAsync(string sub, CancellationToken ct)
    {
        var variables = new JObject
        {
            ["url"] = "/r/" + sub,
            ["iterator"] = JValue.CreateNull(),
            ["sortBy"] = _nonExplicitOnly || _preferTop ? "TOP" : "RANDOM",
            ["filter"] = "VIDEO",
            ["limit"] = 1,
        };

        var data = await RequestGraphQlAsync(SubredditQuery, variables, ct).ConfigureAwait(false);
        // Transport / HTTP / GraphQL failure: we learned nothing about the sub, so the caller
        // must not persist a verdict from this.
        if (data == null) return new SubProbe { Ok = false, Error = "offline" };

        var node = data["getSubreddit"];
        if (node == null || node.Type == JTokenType.Null)
        {
            // Ask exactly once more. RequestGraphQlAsync holds the 1.1s politeness gap itself,
            // so this second call is already paced without a delay of our own.
            data = await RequestGraphQlAsync(SubredditQuery, variables, ct).ConfigureAwait(false);
            if (data == null) return new SubProbe { Ok = false, Error = "offline" };
            node = data["getSubreddit"];
            if (node == null || node.Type == JTokenType.Null)
            {
                Serilog.Log.Debug("[FYP online] probe r/{Sub}: not on scrolller (null twice)", sub);
                return new SubProbe { Ok = false };
            }
        }

        int? videos = (int?)node["videoCount"];
        Log.Debug("[FYP online] probe r/{Sub}: ok, {N} videos", sub, videos);
        // videoCount 0 is still Ok — the sub exists and has stills; the picker says so rather
        // than pretending the sub is missing.
        return new SubProbe { Ok = true, VideoCount = videos };
    }

    /// <summary>
    /// Which scrolller filter this request asks for, or null when nothing the caller can
    /// render is left alive on the channel. Mutates the channel's rotation bit exactly the
    /// way the video path always has.
    /// </summary>
    private static string? ChooseFilter(FeedChannelState channel, FeedMediaKind kind)
    {
        switch (kind)
        {
            // Stills have only one source filter, so there is nothing to rotate.
            case FeedMediaKind.Image:
                return channel.PictureFilterDead ? null : "PICTURE";

            // GIF pages only (the web feed's exact GalleryFilter for "GIFs") — the caller
            // renders the still poster each GIF post carries. Never PICTURE, never VIDEO.
            case FeedMediaKind.GifStill:
                return channel.GifFilterDead ? null : "GIF";

            // The same GIF pages, taken as clips (the Back Room). Never VIDEO: those are
            // full-length uploads a 384 px surface cannot use, and an empty VIDEO page on a
            // gif-only sub used to exhaust the channel for the whole tenant.
            case FeedMediaKind.GifClip:
                return channel.GifFilterDead ? null : "GIF";

            // VIDEO and GIF alternate so gif-heavy subreddits still produce (scrolller
            // GIFs are silent webm — video entries to the feed either way). A filter that
            // comes back empty twice is retired for the channel.
            case FeedMediaKind.Video:
            {
                if (channel.VideoFilterDead && channel.GifFilterDead) return null;
                string filter = channel.VideoFilterDead ? "GIF"
                              : channel.GifFilterDead ? "VIDEO"
                              : channel.NextFilterIsGif ? "GIF" : "VIDEO";
                channel.NextFilterIsGif = !channel.NextFilterIsGif;
                return filter;
            }

            // Three-way rotation, skipping whatever is retired. The cursor is per-channel
            // (FeedChannelState.AnyRotation) so a channel's filter order doesn't depend on
            // how often the other channels happened to be polled.
            default:
            {
                bool video = !channel.VideoFilterDead;
                bool gif = !channel.GifFilterDead;
                bool picture = !channel.PictureFilterDead;
                if (!video && !gif && !picture) return null;
                int tick = channel.AnyRotation++;
                if (channel.AnyRotation >= 3) channel.AnyRotation = 0;
                for (int i = 0; i < 3; i++)
                {
                    switch ((tick + i) % 3)
                    {
                        case 0: if (video) return "VIDEO"; break;
                        case 1: if (gif) return "GIF"; break;
                        default: if (picture) return "PICTURE"; break;
                    }
                }
                return null;
            }
        }
    }

    /// <summary>One scrolller post → one feed entry, or null when it has no source of the
    /// requested shape. Id shape "scrolller/&lt;sub&gt;/&lt;postId&gt;" — path-style on purpose:
    /// segIds are "id:k", so ids must never contain ':', and the middle segment is what
    /// lets clip-viewed reports attribute dwell back to the channel.</summary>
    /// <param name="stills">true for a PICTURE page (map to a static "image" entry),
    /// false for VIDEO/GIF (map to a "video" entry with a poster).</param>
    /// <param name="filter">The page's filter (VIDEO, GIF, PICTURE): labels the urls for the
    /// device cache (<see cref="ScrolllerReuse.Label"/>) so a cached file can be reused by niche.
    /// A GIF post is always taken as its webm/mp4 rendition or its static poster, never as a
    /// real .gif (<see cref="RemoteMediaFormats"/> admits none).</param>
    internal static FypAssetManifest.Entry? MapItem(JToken item, string sub, bool stills, string? filter = null)
    {
        var sources = item["mediaSources"] as JArray;
        if (sources == null || sources.Count == 0) return null;

        var best = stills
            ? PickSource(sources, RemoteMediaFormats.IsRemoteImage, MaxSourceWidth)
            : PickSource(sources, RemoteMediaFormats.IsRemoteVideo, MaxClipShortSide, shortSide: true);
        if (best == null) return null;

        long postId = (long?)item["id"] ?? 0;
        if (postId <= 0 || HiddenPosts.Contains(postId)) return null;

        var title = ((string?)item["title"] ?? "").Trim();
        if (title.Length > 90) title = title[..87] + "...";

        var bestUrl = (string?)best["url"] ?? "";
        // The card-sized sibling: same shape, same accept filter, a lower width cap. Only
        // stamped when it is a DIFFERENT file - a post whose best rendition already fits
        // the cap has no smaller one to offer.
        var small = stills
            ? PickSource(sources, RemoteMediaFormats.IsRemoteImage, MaxSmallStillWidth)
            : PickSource(sources, RemoteMediaFormats.IsRemoteVideo, MaxSmallClipWidth);
        var smallUrl = (string?)small?["url"];
        if (string.IsNullOrEmpty(smallUrl) || string.Equals(smallUrl, bestUrl, StringComparison.Ordinal)) smallUrl = null;

        var entry = new FypAssetManifest.Entry
        {
            Id = $"scrolller/{sub}/{postId}",
            Url = bestUrl,
            SmallUrl = smallUrl,
            // scrolller "GIFs" arrive as silent webm/mp4, so the only two shapes an entry
            // can take are a clip and a static still.
            Type = stills ? RemoteMediaFormats.TypeImage : RemoteMediaFormats.TypeVideo,
            Filename = title.Length > 0 ? title : $"r/{sub}",
            Folder = "r/" + sub,
            Width = (int?)best["width"],
            Height = (int?)best["height"],
            Origin = RemoteMediaFormats.OriginOnline,
            // Every post carries webp/jpg stills alongside its renditions, so a video tile
            // gets a poster for free. A still entry IS the poster.
            PosterUrl = stills
                ? null
                : (string?)PickSource(sources, RemoteMediaFormats.IsRemoteImage, MaxPosterWidth)?["url"],
        };

        // The source and the validator every consumer gates on must agree; if they ever
        // don't, the entry is dropped here rather than dying downstream as a black tile.
        if (!RemoteMediaFormats.Validate(entry, out var reason))
        {
            Log.Debug("[FYP online] dropped r/{Sub} post {Post}: {Reason}", sub, postId, reason);
            return null;
        }
        ScrolllerReuse.Label(entry, sub, ScrolllerReuse.LabelFor(filter, stills),
            smallUrl != null ? (int?)small?["width"] : null, smallUrl != null ? (int?)small?["height"] : null);
        return entry;
    }

    /// <summary>
    /// Largest acceptable rendition at or under <paramref name="maxWidth"/>; a source over
    /// the cap only wins when nothing smaller exists. Shared by the video pick, the still
    /// pick and the poster pick so the three can never drift apart.
    ///
    /// <c>_thumb</c> sources are skipped for every shape: on the video side it's the
    /// preview loop rather than the clip, and on the still side it's a grid thumbnail that
    /// would look like a downscale bug at flash size. (Divergence from the mobile port,
    /// whose <c>pickPosterUrl</c> neither skips thumbs nor is order-independent.)
    ///
    /// <paramref name="shortSide"/> measures each source by min(width, height) instead of
    /// width, so the cap reads as "720p" for a portrait clip too.
    /// </summary>
    internal static JToken? PickSource(JArray sources, Func<string?, bool> accept, int maxWidth, bool shortSide = false)
    {
        JToken? best = null;
        int bestWidth = -1;
        foreach (var s in sources)
        {
            var url = (string?)s["url"];
            if (string.IsNullOrEmpty(url)) continue;
            if (!accept(url) || url.Contains("_thumb", StringComparison.OrdinalIgnoreCase)) continue;
            int w = (int?)s["width"] ?? 0;
            int h = (int?)s["height"] ?? 0;
            if (shortSide && h > 0 && h < w) w = h;
            bool better = best == null
                || (w <= maxWidth && (bestWidth > maxWidth || w > bestWidth))
                || (w > maxWidth && bestWidth > maxWidth && w < bestWidth);
            if (better) { best = s; bestWidth = w; }
        }
        return best;
    }

    /// <summary>POST one GraphQL operation, globally throttled to ~1 req/s. Returns the
    /// "data" object, or null on transport/HTTP/GraphQL-error failure (logged).</summary>
    private static async Task<JObject?> RequestGraphQlAsync(string query, JObject variables, CancellationToken ct, bool feed = false)
    {
        // Licence switch off: answer exactly like a failed request, so every caller falls back
        // the way it already does when the network is down. Nothing leaves the machine.
        if (!ScrolllerPolicy.Enabled) return null;
        // Offline Mode cuts every connection (review PV2, Z4): the post list is asked for nothing either.
        if (CoreSettings.Current.OfflineMode) return null;
        if (UtcNow().Ticks < Volatile.Read(ref _outageUntilTicks)) return null;
        await RequestGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = UtcNow();
            if (now.Ticks < Volatile.Read(ref _outageUntilTicks)) return null;
            if (!SkipMinRequestGapForTests)
            {
                var wait = MinRequestGap - (now - _lastRequestUtc);
                if (wait > TimeSpan.Zero) await Task.Delay(wait, ct).ConfigureAwait(false);
            }
            _lastRequestUtc = UtcNow();

            var body = new JObject
            {
                ["query"] = query,
                ["variables"] = variables,
                ["authorization"] = JValue.CreateNull(),
            };
            var payload = body.ToString(Newtonsoft.Json.Formatting.None);
            using var resp = SendGraphQlOverride != null
                ? await SendGraphQlOverride(payload, ct).ConfigureAwait(false)
                : await PostGraphQlAsync(payload, ct).ConfigureAwait(false);
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                int code = (int)resp.StatusCode;
                if (IsOutageStatus(code))
                {
                    if (_consecutiveOutageFailures == 0)
                        Serilog.Log.Warning("[FYP online] scrolller API HTTP {Code} (body {Bytes} bytes)",
                            code, text?.Length ?? 0);
                    NoteOutageFailure(UtcNow(), $"HTTP {code}");
                }
                else
                {
                    Serilog.Log.Warning("[FYP online] scrolller API HTTP {Code} (body {Bytes} bytes)",
                        code, text?.Length ?? 0);
                }
                return null;
            }
            var parsed = JObject.Parse(text);
            if (parsed["errors"] is JArray { Count: > 0 } errors)
            {
                Log.Warning("[FYP online] scrolller GraphQL error: {E}",
                    (string?)errors[0]?["message"] ?? "unknown");
                return null;
            }
            if (parsed["data"] is not JObject data) return null;
            if (data["getSubreddit"] is JObject)
            {
                NoteOutageRecovered();
                return data;
            }

            // The picker can probe several unknown names in a row.
            if (!feed) return data;

            // Classify before the next queued request can pass the cooldown check.
            // One missing channel still uses its own strike count. Two distinct
            // channels failing together indicate a service outage (#1943).
            var url = (string?)variables["url"];
            var received = UtcNow();
            if (_firstNullUrl == null || received - _lastNullUtc > TimeSpan.FromMinutes(6))
            {
                _firstNullUrl = url;
                _multipleNulls = false;
            }
            _lastNullUtc = received;
            if (!_multipleNulls && string.Equals(url, _firstNullUrl, StringComparison.OrdinalIgnoreCase))
                return data;

            _multipleNulls = true;
            if (_consecutiveOutageFailures == 0) _consecutiveOutageFailures = 1;
            NoteOutageFailure(received, "getSubreddit=null");
            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return null; }
        catch (OperationCanceledException)
        {
            if (_consecutiveOutageFailures == 0)
                Log.Warning("[FYP online] scrolller request timed out");
            NoteOutageFailure(UtcNow(), "timeout");
            return null;
        }
        catch (HttpRequestException ex)
        {
            if (_consecutiveOutageFailures == 0)
                Log.Warning("[FYP online] scrolller request failed: {E}", ex.Message);
            NoteOutageFailure(UtcNow(), ex.GetType().Name);
            return null;
        }
        catch (Exception ex)
        {
            Log.Warning("[FYP online] scrolller request failed: {E}", ex.Message);
            return null;
        }
        finally { RequestGate.Release(); }
    }

    private static async Task<HttpResponseMessage> PostGraphQlAsync(string payload, CancellationToken ct)
    {
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        return await Http.PostAsync(Endpoint, content, ct).ConfigureAwait(false);
    }
}
