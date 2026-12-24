using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.Deeper;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Services
{
    /// <summary>The four things people share on the catalogue.</summary>
    public enum CatalogueKind { Enhancements, Presets, Sessions, Mods }

    /// <summary>What the list was asked for. A blank search, tag or sort is not sent.</summary>
    public sealed record CatalogueQuery(CatalogueKind Kind, string? Search = null, string? Tag = null, string? Sort = null, int Page = 1);

    /// <summary>One shared thing. Whatever the website leaves out is null or empty.</summary>
    /// <param name="Count">Views for an enhancement, downloads for the rest.</param>
    /// <param name="External">The file sits with its creator: the address opens in the browser and CCP never downloads it.</param>
    /// <param name="ThumbUrl">Already checked by <see cref="CatalogueBrowse.PictureAllowed"/>, or null.</param>
    /// <param name="DownloadUrl">Always on the catalogue's own host: an item with any other address is not listed.</param>
    public sealed record CatalogueItem(CatalogueKind Kind, string Id, string Title, string Creator, string DownloadUrl)
    {
        public string? Description { get; init; }
        public string? Remixer { get; init; }
        public IReadOnlyList<string> Tags { get; init; } = Array.Empty<string>();
        public string? Difficulty { get; init; }
        public int? Minutes { get; init; }
        public int Count { get; init; }
        public string? ModVersion { get; init; }
        /// <summary>Only enhancements carry one.</summary>
        public string? License { get; init; }
        public string? ThumbUrl { get; init; }
        public string? VideoUrl { get; init; }
        public bool External { get; init; }
        public Vr.VrCaps? Vr { get; init; }

        /// <summary>The same thing as the "for this video" lookup hands out, so both go through one download.</summary>
        public CatalogueEntry ToEntry() => new(Id, Title, Description ?? "", Creator, Remixer, Tags.ToList(),
            License, Count, VideoUrl ?? "", ThumbUrl, DownloadUrl) { Vr = Vr };
    }

    /// <summary>One page of the list.</summary>
    public sealed record CatalogueListPage(CatalogueKind Kind, int Page, int PageSize, int Matched, int Total,
        IReadOnlyList<string> TopTags, IReadOnlyList<CatalogueItem> Items)
    {
        /// <summary>A page past the end answers with no items, whatever it says it matched.</summary>
        public bool HasMore => Items.Count > 0 && (long)Page * PageSize < Matched;
    }

    /// <summary>What a page of the catalogue came back as.</summary>
    public abstract record BrowseResult
    {
        public sealed record Page(CatalogueListPage List) : BrowseResult;
        /// <summary>No answer from the website.</summary>
        public sealed record Offline : BrowseResult;
        /// <summary>A test profile with no loopback address: CCP does not ask the real website.</summary>
        public sealed record TestProfile : BrowseResult;
        /// <summary>404: the website does not have the list yet.</summary>
        public sealed record NotThereYet : BrowseResult;
        /// <summary>429: too many questions in a short time. Nothing is wrong; ask again a little later.</summary>
        public sealed record Busy : BrowseResult;
        /// <summary>The website answered with a fault, or with something that is not the list.</summary>
        public sealed record ServerFault : BrowseResult;
    }

    /// <summary>What a preset or session download came back as.</summary>
    public enum CatalogueFetch { Saved, Refused, Offline, Failed, Gone }

    /// <summary>
    /// The public list behind Library &gt; Catalogue: GET {base}/api/catalogue/browse. No sign-in is needed and none is
    /// sent. The address follows <see cref="CatalogueClient.ResolveBaseUrl"/>, so a test profile never reaches the real
    /// website. Downloads stay on the catalogue's own host, redirects are not followed and every answer has a size cap.
    /// </summary>
    public sealed class CatalogueBrowse
    {
        public const int ListMaxBytes = 4 * 1024 * 1024;
        /// <summary>The website caps a shared preset or session at 1 MB.</summary>
        public const int FileMaxBytes = 2 * 1024 * 1024;
        public const int PictureMaxBytes = 4 * 1024 * 1024;
        private static readonly TimeSpan ListWait = TimeSpan.FromSeconds(15), FileWait = TimeSpan.FromSeconds(45);

        private static readonly Dictionary<CatalogueKind, string[]> SortKeys = new()
        {
            [CatalogueKind.Enhancements] = new[] { "views", "newest" },
            [CatalogueKind.Presets] = new[] { "newest", "downloads" },
            [CatalogueKind.Sessions] = new[] { "newest", "downloads", "shortest", "longest" },
            [CatalogueKind.Mods] = new[] { "newest", "downloads" },
        };

        // One pair of clients per process; a test handler gets its own. Neither follows a redirect.
        private static HttpClient? _shared, _sharedPictures;
        private readonly HttpClient _http, _pictures;
        private readonly string? _base;
        private CancellationTokenSource? _latest;

        /// <param name="handler">Test seam. It never leaves the process, so it keeps the real address.</param>
        public CatalogueBrowse(string appVersion, HttpMessageHandler? handler = null)
            : this(appVersion, handler, handler != null ? CatalogueClient.RealBaseUrl : CatalogueClient.ResolveBaseUrl(
                Environment.GetEnvironmentVariable("CCP_CATALOGUE_BASE_URL"),
                !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CCP_USERDATA_DIR")))) { }

        internal CatalogueBrowse(string appVersion, HttpMessageHandler? handler, string? baseUrl)
        {
            _base = baseUrl;
            _http = handler != null ? Build(handler, appVersion)
                : _shared ??= Build(new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All }, appVersion);
            _pictures = handler != null ? _http : _sharedPictures ??= Build(UrlSafety.CreateGuardedHandler(), appVersion);
        }

        private static HttpClient Build(HttpMessageHandler handler, string appVersion)
        {
            var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };   // each call brings its own wait
            http.DefaultRequestHeaders.Add("X-Client-Version", appVersion);
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"ConditioningControlPanel/{appVersion}");
            return http;
        }

        public static string KeyOf(CatalogueKind kind) => kind.ToString().ToLowerInvariant();

        /// <summary>The orders the website knows for a kind; the first is the one it uses unasked.</summary>
        public static IReadOnlyList<string> Sorts(CatalogueKind kind) => SortKeys[kind];

        /// <summary>The website's own page for a kind, for "open it in your browser".</summary>
        public string WebsiteUrl(CatalogueKind kind) =>
            (_base ?? CatalogueClient.RealBaseUrl) + (kind == CatalogueKind.Enhancements ? "/catalogue" : "/catalogue/" + KeyOf(kind));

        internal string? ListUrl(CatalogueQuery q)
        {
            if (_base == null) return null;
            var url = new StringBuilder(_base).Append("/api/catalogue/browse?kind=").Append(KeyOf(q.Kind)).Append("&page=").Append(Math.Max(1, q.Page));
            if (q.Sort is { } sort && SortKeys[q.Kind].Contains(sort)) url.Append("&sort=").Append(sort);
            if (q.Search?.Trim() is { Length: > 0 } search) url.Append("&q=").Append(Uri.EscapeDataString(Cut(search, 100)));
            if (q.Tag?.Trim() is { Length: > 0 } tag) url.Append("&tag=").Append(Uri.EscapeDataString(tag));
            return url.ToString();
        }

        /// <summary>Ask for a list and drop whatever was asked before. Null when a newer question overtook this one.</summary>
        public async Task<BrowseResult?> LatestAsync(CatalogueQuery query, CancellationToken ct = default)
        {
            // Not disposed: the one that overtakes it may still be about to cancel it, and it holds no timer.
            var mine = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Interlocked.Exchange(ref _latest, mine)?.Cancel();
            try
            {
                var result = await BrowseAsync(query, mine.Token).ConfigureAwait(false);
                return mine.IsCancellationRequested ? null : result;
            }
            catch (OperationCanceledException) { return null; }
        }

        /// <summary>One page of the list. Throws only when <paramref name="ct"/> is cancelled.</summary>
        public async Task<BrowseResult> BrowseAsync(CatalogueQuery query, CancellationToken ct = default)
        {
            if (ListUrl(query) is not { } url)
            {
                Log.Information("[Catalogue] Test profile without a loopback CCP_CATALOGUE_BASE_URL: the list stays off");
                return new BrowseResult.TestProfile();
            }
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
            wait.CancelAfter(ListWait);
            try
            {
                using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, wait.Token).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.NotFound) return new BrowseResult.NotThereYet();
                if (response.StatusCode == HttpStatusCode.TooManyRequests) return new BrowseResult.Busy();
                if (!response.IsSuccessStatusCode)
                {
                    Log.Warning("[Catalogue] List {Kind} answered {Status}", query.Kind, (int)response.StatusCode);
                    return new BrowseResult.ServerFault();
                }
                var body = await ReadAsync(response, ListMaxBytes, wait.Token).ConfigureAwait(false);
                return body != null && Parse(Encoding.UTF8.GetString(body), query) is { } page
                    ? new BrowseResult.Page(page) : new BrowseResult.ServerFault();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or IOException)
            {
                Log.Information("[Catalogue] List {Kind} did not arrive: {Error}", query.Kind, ex.Message);
                return new BrowseResult.Offline();
            }
        }

        /// <summary>The answer as a page, or null when it is not the list. One odd item never costs the others.</summary>
        internal CatalogueListPage? Parse(string body, CatalogueQuery query)
        {
            JObject root;
            try
            {
                using var reader = new JsonTextReader(new StringReader(body)) { DateParseHandling = DateParseHandling.None, MaxDepth = 32 };
                if (JToken.ReadFrom(reader) is not JObject o || o["items"] is not JArray) return null;
                root = o;
            }
            catch (JsonException) { return null; }

            var items = new List<CatalogueItem>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var token in (JArray)root["items"]!)
            {
                if (token is not JObject raw || Text(raw["id"], 100) is not { } id || !seen.Add(id)) continue;
                var address = raw["download_url"] is JValue { Type: JTokenType.String } d ? (string)d! : null;
                if (!SameHost(address))
                {
                    Log.Warning("[Catalogue] Item {Id} left out: its download is not on the catalogue's own host", id);
                    continue;
                }
                var thumb = raw["thumb_url"] is JValue { Type: JTokenType.String } t ? (string)t! : null;
                items.Add(new CatalogueItem(query.Kind, id, Text(raw["title"], 200) ?? id, Text(raw["creator_name"], 100) ?? "", address!)
                {
                    Description = Text(raw["description"], 2000),
                    Remixer = Text(raw["remixer_name"], 100),
                    Tags = Texts(raw["tags"], 12),
                    Difficulty = Text(raw["difficulty"], 20)?.ToLowerInvariant(),
                    Minutes = Number(raw["duration_minutes"]) is > 0 and var minutes ? minutes : null,
                    Count = Math.Max(0, Number(raw["count"]) ?? 0),
                    ModVersion = Text(raw["mod_version"], 40),
                    License = Text(raw["license"], 40),
                    VideoUrl = Text(raw["video_url"], 500),
                    External = query.Kind == CatalogueKind.Mods || raw["external"] is JValue { Type: JTokenType.Boolean, Value: true },
                    ThumbUrl = PictureAllowed(thumb) ? thumb : null,
                    Vr = raw["vr"] is JObject vr ? Services.Vr.VrCaps.Parse(vr) : null,
                });
            }
            var tags = (root["top_tags"] as JArray)?.OfType<JObject>().Select(t => Text(t["tag"], 60)).OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(16).ToArray() ?? Array.Empty<string>();
            int matched = Math.Max(Number(root["matched"]) ?? 0, 0);
            return new CatalogueListPage(query.Kind, Math.Max(1, query.Page), Math.Clamp(Number(root["page_size"]) ?? 24, 1, 500),
                matched, Math.Max(matched, Number(root["total"]) ?? 0), tags, items);
        }

        /// <summary>Same scheme, host and port as the catalogue, and no name or password in the address. Under a loopback
        /// base every loopback name is the same host: a development copy at 127.0.0.1 writes localhost in its addresses.</summary>
        internal bool SameHost(string? url) =>
            _base != null && Uri.TryCreate(url, UriKind.Absolute, out var u) && Uri.TryCreate(_base, UriKind.Absolute, out var home)
            && u.UserInfo.Length == 0 && u.Port == home.Port
            && string.Equals(u.Scheme, home.Scheme, StringComparison.OrdinalIgnoreCase)
            && (string.Equals(u.IdnHost, home.IdnHost, StringComparison.OrdinalIgnoreCase) || (u.IsLoopback && home.IsLoopback));

        /// <summary>https pictures from anywhere public (the website keeps them on its storage host). A stand-in on this PC
        /// only shows its own.</summary>
        internal bool PictureAllowed(string? url) => SameHost(url)
            || (_base != null && _base.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.UserInfo.Length == 0);

        /// <summary>A picture's bytes, or null. Private addresses are refused where the connection is made.</summary>
        public async Task<byte[]?> PictureAsync(string? url, CancellationToken ct = default)
        {
            if (!PictureAllowed(url)) return null;
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
            wait.CancelAfter(ListWait);
            try
            {
                using var response = await (SameHost(url) ? _http : _pictures)
                    .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, wait.Token).ConfigureAwait(false);
                return response.IsSuccessStatusCode ? await ReadAsync(response, PictureMaxBytes, wait.Token).ConfigureAwait(false) : null;
            }
            catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or IOException) { return null; }
        }

        /// <summary>
        /// Download a preset or session into <paramref name="folder"/> under the name a dropped file has
        /// (<c>.preset.json</c>, <c>.session.json</c>), for the import that already takes dropped files. Never throws
        /// but for <paramref name="ct"/>.
        /// </summary>
        public async Task<(CatalogueFetch Outcome, string? Path)> DownloadAsync(CatalogueItem item, string folder, CancellationToken ct = default)
        {
            var ending = item.Kind switch { CatalogueKind.Presets => ".preset.json", CatalogueKind.Sessions => ".session.json", _ => null };
            if (ending == null || item.External || !SameHost(item.DownloadUrl))
            {
                Log.Warning("[Catalogue] Download refused: {Kind} {Id}", item.Kind, item.Id);
                return (CatalogueFetch.Refused, null);
            }
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
            wait.CancelAfter(FileWait);
            try
            {
                using var response = await _http.GetAsync(item.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, wait.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    Log.Warning("[Catalogue] Download {Id} answered {Status}", item.Id, (int)response.StatusCode);
                    return (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone ? CatalogueFetch.Gone : CatalogueFetch.Failed, null);
                }
                if (await ReadAsync(response, FileMaxBytes, wait.Token).ConfigureAwait(false) is not { Length: > 0 } bytes) return (CatalogueFetch.Failed, null);
                Directory.CreateDirectory(folder);
                var name = CatalogueLookup.SanitizeForFilename(item.Title);
                var path = Path.Combine(folder, (name.Length > 0 ? name : "catalogue") + ending);
                await File.WriteAllBytesAsync(path, bytes, ct).ConfigureAwait(false);
                return (CatalogueFetch.Saved, path);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException)
            {
                Log.Information("[Catalogue] Download {Id} did not arrive: {Error}", item.Id, ex.Message);
                return (CatalogueFetch.Offline, null);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[Catalogue] Download {Id} could not be kept", item.Id);
                return (CatalogueFetch.Failed, null);
            }
        }

        /// <summary>The whole answer, or null once it passes the cap (whatever length it claimed).</summary>
        private static async Task<byte[]?> ReadAsync(HttpResponseMessage response, int cap, CancellationToken ct)
        {
            if (response.Content.Headers.ContentLength > cap) return null;
            await using var from = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var into = new MemoryStream();
            var part = new byte[16 * 1024];
            for (int n; (n = await from.ReadAsync(part, ct).ConfigureAwait(false)) > 0;)
            {
                if (into.Length + n > cap) return null;
                into.Write(part, 0, n);
            }
            return into.ToArray();
        }

        /// <summary>One line of plain text, or null: no line breaks or control characters, and never endless.</summary>
        private static string? Text(JToken? token, int most)
        {
            if (token is not JValue { Value: not null } value) return null;
            var text = new string(value.ToString(System.Globalization.CultureInfo.InvariantCulture)
                .Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
            return text.Length == 0 ? null : Cut(text, most);
        }

        private static string Cut(string text, int most)
        {
            if (text.Length <= most) return text;
            return text[..(char.IsHighSurrogate(text[most - 1]) ? most - 1 : most)].TrimEnd();
        }

        private static IReadOnlyList<string> Texts(JToken? token, int most) =>
            (token as JArray)?.Select(t => Text(t, 60)).OfType<string>().Take(most).ToArray() ?? Array.Empty<string>();

        private static int? Number(JToken? token) => token is JValue { Type: JTokenType.Integer or JTokenType.Float or JTokenType.String } v
            && double.TryParse(v.ToString(System.Globalization.CultureInfo.InvariantCulture), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var n) && n is >= 0 and <= int.MaxValue ? (int)Math.Round(Math.Min(n, int.MaxValue)) : null;
    }
}
