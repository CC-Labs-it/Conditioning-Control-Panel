using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using CCP.Core.Vr;
using ConditioningControlPanel.Models;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Services.Vr
{
    /// <summary>
    /// What the home bridge (CCP.Core.Vr.VrBridge) reads from this app, answered the way the owner's kit
    /// servers read it from settings.json (C:/wt-vr-kit/dtrh/serve-dtrh.mjs <c>mediaSettingsFrom</c>,
    /// C:/wt-vr-kit/dome/serve-dome.mjs <c>activePhrases</c> and <c>/__dome/fyp_stats.json</c>), so the
    /// headset page sees the same answers from a tester's CCP as from the kit.
    ///
    /// <para>The bridge calls these from its own worker threads. Every read here is a snapshot that
    /// never throws: a failed read answers "nothing", never an exception into the bridge.</para>
    ///
    /// <para>The HypnoTube page is resolved by the host's in-app browser (<see cref="Resolver"/>, set
    /// by MainWindow: the real page opened visible and muted). This class never fetches a page.</para>
    /// </summary>
    public sealed class VrBridgeSources : IVrBridgeSources
    {
        /// <summary>The own-library cap of the kit manifest (DtrhAssetManifest, media.js precedent).</summary>
        public const int MaxOwnFiles = 5000;

        /// <summary>Opens the video's page in the in-app browser and reads it; null when it could not.</summary>
        public Func<string, CancellationToken, Task<VrVideoInfo?>> Resolver { get; }

        /// <summary>Settings, own files and the stats path: swappable for tests, the app's own by default.</summary>
        public Func<AppSettings?> Settings { get; init; } = () => CoreSettings.HasProvider ? CoreSettings.Current : null;
        public Func<IEnumerable<(string Full, string Rel, long Bytes, bool IsImage)>> OwnPool { get; init; } =
            ActivePool;
        public Func<string> StatsPath { get; init; } = () => Path.Combine(CorePaths.UserData, "fyp_stats.json");

        /// <summary>Lane POSTER: the VR index's thumbnail for an id (its <c>thumbnail_url</c>), and the catalogue lookup
        /// on CCP's own server for an id the index has no thumbnail for. Neither ever opens a HypnoTube page.</summary>
        public Func<string, string?> IndexThumbnail { get; init; } = id => VrService.Current?.Index.Find(id)?.Thumbnail;
        public Func<string, CancellationToken, Task<(string? Title, string? Thumb)>> CatalogueLookup { get; init; } =
            VrIndexService.LookupTitleAsync;

        /// <summary>One catalogue lookup per id for the app's life (a failed call is forgotten and asked again).</summary>
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Task<Uri?>> _lookedUp = new(StringComparer.Ordinal);
        internal const int MaxLookedUp = 512;
        internal static readonly TimeSpan LookupTimeout = TimeSpan.FromSeconds(20);

        public VrBridgeSources(Func<string, CancellationToken, Task<VrVideoInfo?>> resolver)
        {
            Resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        }

        public async Task<VrVideoInfo?> ResolveVideoAsync(string videoId, CancellationToken ct)
        {
            if (!VrIntent.IsTrackId(videoId)) return null;
            try { return await Resolver(videoId, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                Log.Information("[VR bridge] resolve failed: {Kind}", ex.GetType().Name);
                return null;
            }
        }

        /// <summary>
        /// Lane POSTER: the headset picker's thumbnail for a HypnoTube id, from the catalogue the app already knows:
        /// the VR index's thumbnail first, else one catalogue lookup on CCP's server (kept for the app's life).
        /// Null when neither has one. A thumbnail never opens or reads the video's page.
        /// </summary>
        public async Task<Uri?> GetPosterUrlAsync(string videoId, CancellationToken ct)
        {
            if (!VrIntent.IsTrackId(videoId)) return null;
            try
            {
                var fromIndex = PosterUriOf(IndexThumbnail(videoId));
                if (fromIndex != null) return fromIndex;
                if (_lookedUp.Count >= MaxLookedUp) _lookedUp.Clear();
                var task = _lookedUp.GetOrAdd(videoId, LookUpPosterAsync);
                return await task.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                Log.Information("[VR bridge] poster lookup failed: {Kind}", ex.GetType().Name);
                return null;
            }
        }

        private async Task<Uri?> LookUpPosterAsync(string videoId)
        {
            await Task.Yield();   // in the table before a failure below can take it out again
            try
            {
                using var cts = new CancellationTokenSource(LookupTimeout);
                var found = await CatalogueLookup(videoId, cts.Token).ConfigureAwait(false);
                return PosterUriOf(found.Thumb);
            }
            catch
            {
                _lookedUp.TryRemove(videoId, out _);   // a failed call is asked again next time, a plain "none" is kept
                return null;
            }
        }

        /// <summary>A thumbnail address the bridge may fetch: absolute https only; blank or anything else is none.</summary>
        public static Uri? PosterUriOf(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            return Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps ? u : null;
        }

        public VrMediaSettings GetMediaSettings() => MediaSettingsFrom(SafeSettings());

        public IReadOnlyList<VrOwnFile> GetOwnFiles()
        {
            try { return OwnFilesFrom(OwnPool(), MaxOwnFiles, new Random()); }
            catch (Exception ex)
            {
                Log.Information("[VR bridge] own files failed: {Kind}", ex.GetType().Name);
                return Array.Empty<VrOwnFile>();
            }
        }

        public IReadOnlyList<string> GetActivePhrases() => ActivePhrases(SafeSettings()?.SubliminalPool);

        public string? GetFypStatsJson()
        {
            try { return ReadStatsFile(StatsPath()); }
            catch { return null; }
        }

        private AppSettings? SafeSettings()
        {
            try { return Settings(); } catch { return null; }
        }

        // ---- the pure reads (tested) ----

        /// <summary>
        /// serve-dtrh's <c>mediaSettingsFrom</c>: the source as the app keeps it ("local" for anything
        /// else), consent = either remote consent (AppSettings.HasRemoteMediaConsent), offline mode.
        /// No settings at all reads as local, no consent, not offline.
        /// </summary>
        public static VrMediaSettings MediaSettingsFrom(AppSettings? s)
        {
            if (s == null) return new VrMediaSettings("local", false, false);
            var src = s.MediaSource is "online" or "mixed" or "local" ? s.MediaSource : "local";
            return new VrMediaSettings(src, s.HasRemoteMediaConsent, s.OfflineMode);
        }

        /// <summary>
        /// serve-dome's <c>activePhrases</c>: the phrases switched on in SubliminalPool, blanks left out,
        /// in the pool's own order. A pool that changes under the read is read again once.
        /// </summary>
        public static IReadOnlyList<string> ActivePhrases(IDictionary<string, bool>? pool)
        {
            if (pool == null) return Array.Empty<string>();
            for (var attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    return pool.Where(kv => kv.Value && !string.IsNullOrWhiteSpace(kv.Key))
                               .Select(kv => kv.Key)
                               .ToList();
                }
                catch (InvalidOperationException) { /* edited on the UI thread mid-read: once more */ }
            }
            return Array.Empty<string>();
        }

        /// <summary>
        /// The active pool on either head: Core's game manifest walk (GameMediaManifest.Build, the same images/ and
        /// videos/ walk, browser formats, unticked files out and size caps as WPF DtrhAssetManifest.EnumerateActive),
        /// answered as full paths. Never throws; a failed walk answers nothing.
        /// </summary>
        public static IEnumerable<(string Full, string Rel, long Bytes, bool IsImage)> ActivePool()
        {
            try
            {
                var root = CorePaths.EffectiveAssets;
                if (string.IsNullOrEmpty(root)) return Array.Empty<(string, string, long, bool)>();
                var m = Chaos.GameMediaManifest.Build(root, rel => rel, CoreSettings.Current.DisabledAssetPaths);
                return m.Images.Select(e => (Path.Combine(root, e.Url), e.Url, 0L, true))
                    .Concat(m.Videos.Select(e => (Path.Combine(root, e.Url), e.Url, 0L, false)))
                    .ToList();
            }
            catch (Exception ex)
            {
                Log.Information("[VR bridge] own pool failed: {Kind}", ex.GetType().Name);
                return Array.Empty<(string, string, long, bool)>();
            }
        }

        /// <summary>
        /// The own library as the bridge serves it: the active pool (DtrhAssetManifest.EnumerateActive:
        /// images/ and videos/, browser formats, unticked files out, size caps), cut to
        /// <paramref name="cap"/> with a sample that keeps the picture-to-video ratio, as the manifest does.
        /// </summary>
        public static IReadOnlyList<VrOwnFile> OwnFilesFrom(
            IEnumerable<(string Full, string Rel, long Bytes, bool IsImage)> pool, int cap, Random rng)
        {
            var images = new List<VrOwnFile>();
            var videos = new List<VrOwnFile>();
            foreach (var it in pool)
            {
                if (string.IsNullOrEmpty(it.Full)) continue;
                if (it.IsImage) images.Add(new VrOwnFile(it.Full, VrOwnKind.Image));
                else videos.Add(new VrOwnFile(it.Full, VrOwnKind.Video));
            }
            var total = images.Count + videos.Count;
            if (total > cap)
            {
                var imgKeep = (int)Math.Round(cap * (double)images.Count / total);
                Downsample(images, imgKeep, rng);
                Downsample(videos, cap - imgKeep, rng);
            }
            images.AddRange(videos);
            return images;
        }

        /// <summary>
        /// serve-dome's <c>/__dome/fyp_stats.json</c>: the file's text as is, only when it is well-formed
        /// JSON; null when absent or broken. Read with sharing, since the FYP may be writing it.
        /// </summary>
        public static string? ReadStatsFile(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            string text;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(fs))
                text = reader.ReadToEnd();
            if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
            try { JToken.Parse(text); }
            catch (Newtonsoft.Json.JsonException) { return null; }
            return text;
        }

        private static void Downsample<T>(List<T> list, int keep, Random rng)
        {
            if (keep < 0) keep = 0;
            if (list.Count <= keep) return;
            for (var i = 0; i < keep; i++)
            {
                var j = i + rng.Next(list.Count - i);
                (list[i], list[j]) = (list[j], list[i]);
            }
            list.RemoveRange(keep, list.Count - keep);
        }
    }
}
