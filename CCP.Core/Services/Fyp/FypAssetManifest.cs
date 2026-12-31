using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace ConditioningControlPanel.Services.Fyp;

/// <summary>
/// Enumerates the user's active preset into the manifest the For You feed consumes over the
/// bridge. Sibling of <see cref="Chaos.DtrhAssetManifest"/> with a richer per-entry shape:
/// the feed's segment grid needs a stable id plus duration/dimensions where known.
///
/// Ids are the forward-slashed path relative to EffectiveAssetsPath — segIds are
/// "<c>id:k</c>", so ids must never contain '<c>:</c>' (relative paths have no drive colon).
/// Durations come from <see cref="VideoMetadataCache"/> when warm; dimensions (and durations
/// for videos LibVLC never touched) are backfilled by the page's own probes via
/// <see cref="FypMetaStore"/>, so the grid gets better with every session.
/// </summary>
internal static class FypAssetManifest
{
    /// <summary>Head seam: video duration in seconds (WPF App.Video.MetadataCache).</summary>
    internal static Func<string, double?>? DurationProvider;

    private static readonly string[] VideoExts = { ".mp4", ".webm", ".m4v" };
    private const long MaxGifBytes = 50L * 1024 * 1024;      // mirrors DtrhAssetManifest caps
    private const long MaxVideoBytes = 500L * 1024 * 1024;
    private const int MaxEntries = 5000;
    private const int MaxWalkDepth = 8;
    private const int MaxDeepLooks = 20_000;

    public sealed class Entry
    {
        // camelCase on the wire — the page reads these directly.
        [Newtonsoft.Json.JsonProperty("id")] public string Id { get; init; } = "";
        [Newtonsoft.Json.JsonProperty("url")] public string Url { get; init; } = "";
        [Newtonsoft.Json.JsonProperty("type")] public string Type { get; init; } = "video";   // "video" | "gif" | "image"
        [Newtonsoft.Json.JsonProperty("filename")] public string Filename { get; init; } = "";
        [Newtonsoft.Json.JsonProperty("folder")] public string Folder { get; init; } = "";
        [Newtonsoft.Json.JsonProperty("durationMs")] public long? DurationMs { get; set; }
        [Newtonsoft.Json.JsonProperty("width")] public int? Width { get; set; }
        [Newtonsoft.Json.JsonProperty("height")] public int? Height { get; set; }
        /// <summary>"online" for remote entries (Scrolller et al.); absent for library files.
        /// The page uses it for the source-mix pick and to keep remote ids out of stats.</summary>
        [Newtonsoft.Json.JsonProperty("origin", NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string? Origin { get; init; }
        /// <summary>Absolute still URL for a video entry — the off-screen poster, so a tile
        /// that hasn't been reached yet shows the frame instead of black. Remote only (the
        /// mobile and web ports have always carried one; desktop did not). Null for library
        /// files and for entries that are already stills.</summary>
        [Newtonsoft.Json.JsonProperty("posterUrl", NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string? PosterUrl { get; init; }
        /// <summary>A SMALLER rendition of the same media (clip &lt;= 640px, still &lt;= 1280px),
        /// for consumers that paint at card size rather than feed size - the Arcademy's SORT
        /// deals off it. Null when the post has no smaller rendition (the main url is it) and
        /// for library files. Remote only; the page never reads it (the host substitutes).</summary>
        [Newtonsoft.Json.JsonProperty("smallUrl", NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string? SmallUrl { get; init; }
    }

    /// <summary>What the limits kept out of one build.</summary>
    internal sealed class LimitHits
    {
        internal int OverCount, TooLarge, TooDeep;
        internal bool StoppedLooking;
        internal int DeepLooksLeft = MaxDeepLooks;
        internal bool Any => OverCount > 0 || TooLarge > 0 || TooDeep > 0 || StoppedLooking;
    }

    /// <summary>Build the asset list for the current EffectiveAssetsPath. Never throws.</summary>
    public static List<Entry> Build(FypMetaStore meta) => Build(meta, out _);

    internal static List<Entry> Build(FypMetaStore meta, out LimitHits hits) => Build(meta, null, out hits);

    /// <summary>The same list, scanned in the background: a big or slow library must not hold the window that asks. The
    /// settings are read before this returns, so call it where they are changed (the UI thread).</summary>
    internal static async Task<(List<Entry> Entries, LimitHits Hits)> BuildAsync(FypMetaStore meta)
    {
        (string, HashSet<string>)? choice = null;
        try { choice = Choice(); }
        catch (Exception ex) { Serilog.Log.Warning("FypAssetManifest settings read failed: {E}", ex.Message); }
        return await Task.Run(() => (Build(meta, choice, out var hits), hits));
    }

    private static (string Root, HashSet<string> Disabled) Choice() => (CorePaths.EffectiveAssets, new HashSet<string>(
        (CoreSettings.Current.DisabledAssetPaths ?? new()).Select(p => p.Replace('\\', '/')),
        StringComparer.OrdinalIgnoreCase));

    private static List<Entry> Build(FypMetaStore meta, (string Root, HashSet<string> Disabled)? choice, out LimitHits hits)
    {
        var entries = new List<Entry>();
        hits = new LimitHits();
        try
        {
            var (root, disabled) = choice ?? Choice();

            Collect(Path.Combine(root, "videos"), root, isVideo: true, entries, disabled, hits);
            Collect(Path.Combine(root, "images"), root, isVideo: false, entries, disabled, hits);

            // Files the page repeatedly failed to decode (HEVC re-encodes Chromium can't play,
            // corrupt downloads) stay out of the feed instead of rendering as dead tiles (#562).
            // Logged so a "my feed is missing clips" report explains itself.
            int failedOut = entries.RemoveAll(e => (meta.Get(e.Id)?.FailStrikes ?? 0) >= FypMetaStore.FailStrikeLimit);
            if (failedOut > 0)
                Serilog.Log.Information(
                    "FypAssetManifest: excluded {N} asset(s) that repeatedly failed to load/decode (fyp_meta.json FailStrikes)",
                    failedOut);

            if (entries.Count > MaxEntries)
            {
                // partial Fisher-Yates, then truncate (DtrhAssetManifest precedent)
                var rng = new Random();
                for (int i = 0; i < MaxEntries; i++)
                {
                    int j = i + rng.Next(entries.Count - i);
                    (entries[i], entries[j]) = (entries[j], entries[i]);
                }
                hits.OverCount = entries.Count - MaxEntries;
                entries.RemoveRange(MaxEntries, entries.Count - MaxEntries);
            }
            if (hits.Any)
                Serilog.Log.Information(
                    "FypAssetManifest: left out {Over} file(s) over the {Max} file limit{More}, {Large} too large (GIF over {Gif} MB, video over {Video} MB), {Deep} folder(s) deeper than {Depth} levels",
                    hits.OverCount, MaxEntries, hits.StoppedLooking ? " (and stopped looking for more)" : "",
                    hits.TooLarge, MaxGifBytes >> 20, MaxVideoBytes >> 20, hits.TooDeep, MaxWalkDepth);

            // Enrich: LibVLC duration cache (videos only) + the page's own probe backfills.
            foreach (var e in entries)
            {
                var m = meta.Get(e.Id);
                if (m != null)
                {
                    e.DurationMs = m.DurationMs;
                    e.Width = m.Width;
                    e.Height = m.Height;
                }
                if (e.DurationMs == null && e.Type == "video")
                {
                    var path = Path.Combine(root, e.Id.Replace('/', Path.DirectorySeparatorChar));
                    var sec = DurationProvider?.Invoke(path);
                    if (sec is > 0) e.DurationMs = (long)(sec.Value * 1000);
                }
            }

            Serilog.Log.Information("FypAssetManifest: {V} videos, {G} gifs ({D} with duration)",
                entries.Count(e => e.Type == "video"), entries.Count(e => e.Type == "gif"),
                entries.Count(e => e.DurationMs != null));
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning("FypAssetManifest.Build failed: {E}", ex.Message);
        }
        return entries;
    }

    private static void Collect(string dir, string root, bool isVideo, List<Entry> entries, HashSet<string> disabled, LimitHits hits)
    {
        if (!Directory.Exists(dir)) return;
        long cap = isVideo ? MaxVideoBytes : MaxGifBytes;
        string Rel(string f) => Path.GetRelativePath(root, f).Replace('\\', '/');
        bool Wanted(string f)
        {
            var ext = Path.GetExtension(f).ToLowerInvariant();
            return (isVideo ? VideoExts.Contains(ext) : ext == ".gif") && (disabled.Count == 0 || !disabled.Contains(Rel(f)));
        }
        foreach (var f in Walk(dir, 0, hits, Wanted))
        {
            if (entries.Count >= MaxEntries * 2) { hits.StoppedLooking = true; return; } // sample later, but bound the walk
            if (!Wanted(f)) continue;
            var rel = Rel(f);
            long len;
            try { len = new FileInfo(f).Length; } catch { continue; }
            if (len > cap) hits.TooLarge++;
            if (len <= 0 || len > cap) continue;
            entries.Add(new Entry
            {
                Id = rel,
                Url = "https://ccp.assets/" + string.Join('/', rel.Split('/').Select(Uri.EscapeDataString)),
                Type = isVideo ? "video" : "gif",
                Filename = Path.GetFileName(f),
                Folder = Path.GetFileName(Path.GetDirectoryName(f)) ?? "",
            });
        }
    }

    /// <summary>Whether a folder below the depth limit holds a wanted file, at any level.
    /// shortcut: one build looks at MaxDeepLooks entries in all such folders together, raise it if the notice stays away on huge trees.</summary>
    private static bool HoldsWanted(string dir, LimitHits hits, Func<string, bool> wanted)
    {
        try
        {
            // Folders count as entries too, so a huge tree without files is bounded as well.
            foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true }))
            {
                if (hits.DeepLooksLeft-- <= 0) return false;
                if (entry is FileInfo && wanted(entry.FullName)) return true;
            }
        }
        catch (Exception ex) { Diag.Swallowed(ex, "For You deep folder look"); }
        return false;
    }

    private static IEnumerable<string> Walk(string dir, int depth, LimitHits hits, Func<string, bool> wanted)
    {
        if (depth > MaxWalkDepth)
        {
            if (hits.DeepLooksLeft > 0 && HoldsWanted(dir, hits, wanted)) hits.TooDeep++;
            yield break;
        }
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(dir); }
        catch { yield break; }
        foreach (var f in files) yield return f;
        IEnumerable<string> subs;
        try { subs = Directory.EnumerateDirectories(dir); }
        catch { yield break; }
        foreach (var d in subs)
        {
            if (Path.GetFileName(d).StartsWith('.')) continue;
            foreach (var f in Walk(d, depth + 1, hits, wanted)) yield return f;
        }
    }
}
