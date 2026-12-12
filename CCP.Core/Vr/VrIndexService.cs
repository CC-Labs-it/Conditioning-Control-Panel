// Moved to CCP.Core on the port line (lane zvr, 2026-12-11) from ConditioningControlPanel/Services/Vr: both heads
// share it. App.* locators became Core seams (Serilog Log, CoreSettings, CorePaths, CoreAccount, LockdownService.Current).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Services.Vr
{
    /// <summary>
    /// Which catalogue videos have VR, by HypnoTube id: GET /api/vr/index (public, no sign-in), cached
    /// on disk for a day so the VR tag and the nudge cost nothing per row. A video not in the index has
    /// no VR: no tag, no nudge.
    ///
    /// <para>The index carries ids and abilities; titles come from the index when it sends them, else
    /// from the catalogue lookup the in-app browser already uses, once per track, and are kept in the
    /// same cache file.</para>
    /// </summary>
    public sealed class VrIndexService
    {
        public static readonly TimeSpan MaxAge = TimeSpan.FromDays(1);

        private static readonly HttpClient Http = Build();
        private static HttpClient Build()
        {
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"ConditioningControlPanel/{CoreReleaseContent.AppVersion}");
            return http;
        }

        private readonly string? _cachePath;
        private readonly object _gate = new();
        private Dictionary<string, VrIndexEntry> _byHt = new(StringComparer.Ordinal);
        private DateTime _fetchedUtc = DateTime.MinValue;
        private int _refreshing;

        /// <summary>Raised (on any thread) when the index or a title changed.</summary>
        public event Action? Changed;

        public VrIndexService(string? cachePath)
        {
            _cachePath = cachePath;
            LoadCache();
        }

        public IReadOnlyList<VrIndexEntry> Entries
        {
            get { lock (_gate) return _byHt.Values.OrderBy(e => e.Title ?? "￿", StringComparer.OrdinalIgnoreCase).ToList(); }
        }

        public VrIndexEntry? Find(string? htId)
        {
            if (string.IsNullOrEmpty(htId)) return null;
            lock (_gate) return _byHt.TryGetValue(htId!, out var e) ? e : null;
        }

        /// <summary>The entry for a HypnoTube page or a catalogue media URL; null when it has no VR.</summary>
        public VrIndexEntry? FindUrl(string? url) => Find(Helpers.HtUrlHelper.TryExtractHtVideoId(url));

        public bool HasVr(string? url) => FindUrl(url) != null;

        public bool IsStale(DateTime nowUtc) => nowUtc - _fetchedUtc >= MaxAge;

        /// <summary>Replaces the table (tests, and the refresh below).</summary>
        public void Apply(IEnumerable<VrIndexEntry> entries, DateTime fetchedUtc)
        {
            lock (_gate)
            {
                var next = new Dictionary<string, VrIndexEntry>(StringComparer.Ordinal);
                foreach (var e in entries)
                {
                    // A title we already learnt survives a refresh that does not send one.
                    var title = e.Title ?? (_byHt.TryGetValue(e.Ht, out var old) ? old.Title : null);
                    var thumb = e.Thumbnail ?? (_byHt.TryGetValue(e.Ht, out var old2) ? old2.Thumbnail : null);
                    next[e.Ht] = e with { Title = title, Thumbnail = thumb };
                }
                _byHt = next;
                _fetchedUtc = fetchedUtc;
            }
        }

        /// <summary>Reads the route's array (API.md GET /api/vr/index). Bad rows are skipped.</summary>
        public static List<VrIndexEntry> Parse(string? json)
        {
            var list = new List<VrIndexEntry>();
            if (string.IsNullOrWhiteSpace(json)) return list;
            JToken root;
            try { root = JToken.Parse(json!); }
            catch (JsonException) { return list; }
            var rows = root as JArray ?? (root["index"] as JArray) ?? new JArray();
            foreach (var row in rows.OfType<JObject>())
            {
                var ht = row["ht"]?.ToString();
                if (!VrIntent.IsTrackId(ht)) continue;
                var caps = VrCaps.Parse(row);
                if (caps == null) continue;
                var title = row["title"]?.ToString();
                var thumb = row["thumbnail_url"]?.ToString();
                list.Add(new VrIndexEntry(ht!, caps,
                    string.IsNullOrWhiteSpace(title) ? null : title,
                    string.IsNullOrWhiteSpace(thumb) ? null : thumb));
            }
            return list;
        }

        /// <summary>Fetches the index when the cached copy is a day old (or <paramref name="force"/>).
        /// Never throws; a failed fetch keeps yesterday's table.</summary>
        public async Task RefreshAsync(bool force = false, CancellationToken ct = default)
        {
            if (!force && !IsStale(DateTime.UtcNow)) return;
            if (Interlocked.Exchange(ref _refreshing, 1) == 1) return;
            try
            {
                using var resp = await Http.GetAsync(VrWire.BaseUrl + "/api/vr/index", ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    Log.Information("[VR] index answered {Status}", (int)resp.StatusCode);
                    return;
                }
                var rows = Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                Apply(rows, DateTime.UtcNow);
                SaveCache();
                Log.Information("[VR] index: {Count} tracks with VR", rows.Count);
                RaiseChanged();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { Log.Information("[VR] index fetch failed: {Kind}", ex.GetType().Name); }
            finally { Interlocked.Exchange(ref _refreshing, 0); }
        }

        /// <summary>
        /// Learns a title per track that has none yet, through the catalogue lookup the in-app browser
        /// uses (one call per track, once; the answer is cached with the index).
        /// </summary>
        public async Task FillTitlesAsync(Func<string, CancellationToken, Task<(string? Title, string? Thumb)>> lookup,
            CancellationToken ct = default)
        {
            var missing = Entries.Where(e => e.Title == null).Select(e => e.Ht).ToList();
            if (missing.Count == 0) return;
            bool any = false;
            foreach (var ht in missing)
            {
                ct.ThrowIfCancellationRequested();
                (string? Title, string? Thumb) found;
                try { found = await lookup(ht, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { continue; }
                if (string.IsNullOrWhiteSpace(found.Title)) continue;
                lock (_gate)
                {
                    if (_byHt.TryGetValue(ht, out var e))
                    {
                        _byHt[ht] = e with { Title = found.Title, Thumbnail = e.Thumbnail ?? found.Thumb };
                        any = true;
                    }
                }
            }
            if (!any) return;
            SaveCache();
            RaiseChanged();
        }

        /// <summary>The head's catalogue lookup (WPF App.CatalogueLookup, Avalonia App.CatalogueLookup); null in tests.</summary>
        public static Func<CatalogueLookup?>? CatalogueProvider { get; set; }

        /// <summary>The catalogue lookup as a title source: the first entry's title and thumbnail.</summary>
        public static async Task<(string? Title, string? Thumb)> LookupTitleAsync(string ht, CancellationToken ct)
        {
            CatalogueLookup? svc;
            try { svc = CatalogueProvider?.Invoke(); } catch { svc = null; }
            if (svc == null) return (null, null);
            var result = await svc.LookupForUrlAsync("https://hypnotube.com/video/" + ht, ct).ConfigureAwait(false);
            return result is LookupResult.Success s && s.Entries.Count > 0
                ? (s.Entries[0].Title, s.Entries[0].ThumbnailPath)
                : (null, null);
        }

        private void RaiseChanged()
        {
            try { Changed?.Invoke(); }
            catch (Exception ex) { Log.Debug("[VR] index Changed handler threw: {E}", ex.Message); }
        }

        // ---- the day-long cache ----

        private sealed class CacheFile
        {
            public DateTime FetchedUtc { get; set; }
            public List<CacheRow> Rows { get; set; } = new();
        }

        private sealed class CacheRow
        {
            public string Ht { get; set; } = "";
            public bool Session { get; set; }
            public bool Show { get; set; }
            public bool Play { get; set; }
            public string? Title { get; set; }
            public string? Thumb { get; set; }
        }

        private void LoadCache()
        {
            if (string.IsNullOrEmpty(_cachePath) || !File.Exists(_cachePath)) return;
            try
            {
                var file = JsonConvert.DeserializeObject<CacheFile>(File.ReadAllText(_cachePath));
                if (file == null) return;
                var rows = file.Rows
                    .Where(r => VrIntent.IsTrackId(r.Ht) && (r.Session || r.Play))
                    .Select(r => new VrIndexEntry(r.Ht, new VrCaps(r.Session, r.Show, r.Play), r.Title, r.Thumb));
                Apply(rows, file.FetchedUtc);
            }
            catch (Exception ex) { Log.Debug("[VR] index cache unreadable: {E}", ex.Message); }
        }

        private void SaveCache()
        {
            if (string.IsNullOrEmpty(_cachePath)) return;
            try
            {
                CacheFile file;
                lock (_gate)
                {
                    file = new CacheFile
                    {
                        FetchedUtc = _fetchedUtc,
                        Rows = _byHt.Values.Select(e => new CacheRow
                        {
                            Ht = e.Ht, Session = e.Caps.Session, Show = e.Caps.Show, Play = e.Caps.Play,
                            Title = e.Title, Thumb = e.Thumbnail,
                        }).ToList(),
                    };
                }
                Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!);
                File.WriteAllText(_cachePath, JsonConvert.SerializeObject(file));
            }
            catch (Exception ex) { Log.Debug("[VR] index cache not saved: {E}", ex.Message); }
        }
    }
}
