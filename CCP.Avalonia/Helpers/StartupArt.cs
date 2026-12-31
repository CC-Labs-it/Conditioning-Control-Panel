using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Helpers
{
    /// <summary>
    /// Startup art prewarm. Building the shell decoded ~4 s of art on the one UI thread under CPU
    /// rendering (fix2/startup trace, WSLg: ModArt.Decode inside the shell constructor, most of it
    /// Skia's high-quality downscale), which froze the splash and made launch lag. Each launch records
    /// which <see cref="ModArt"/> loads its first seconds asked for; the next launch decodes that list
    /// on worker threads, in that order, as soon as the active mod is known, and the UI thread takes
    /// the finished bitmaps (or waits for one in flight, or decodes a not-yet-started one itself).
    ///
    /// <para>Same pixels as before: an entry is keyed by kind, name, width AND the mod override path
    /// resolved at prewarm time, so a mod switch or a moved override misses and decodes as usual.
    /// Each entry is handed out once (ModArt still keeps no general cache); whatever startup did not
    /// take is dropped at <see cref="Finish"/>. Real launches only (App.SplashOnStartup): tests and
    /// renders never start it, so <see cref="Take"/> answers "no entry" and ModArt is unchanged.</para>
    /// </summary>
    internal static class StartupArt
    {
        internal const string ManifestName = "startup-art.json";
        internal const int MaxEntries = 400;

        /// <summary>"o": <see cref="ModArt.TryLoad"/> (override first); "b": <see cref="ModArt.TryLoadBuiltIn"/>.</summary>
        internal readonly record struct Request(string Kind, string Name, int? Width);

        private static ConcurrentDictionary<(Request, string?), Lazy<Bitmap?>>? _warm;
        private static ConcurrentDictionary<Request, int>? _recorded;
        private static int _order;

        internal static bool Recording => Volatile.Read(ref _recorded) is not null;

        /// <summary>
        /// The art a default install's shell asks for in its first seconds, for a launch with no list of its own (the
        /// first launch, which every member coming from the old app has; ccp-bugs #1932). Taken from a real launch's
        /// list (Bambi Sleep mod, Prime) with the mod's own faces turned into the base names a CCP Default profile asks
        /// for (<c>ModTileArt.Candidates</c>: the "_bambi" face first, then the base) and the account's tier badge
        /// left out. A name nobody asks for costs one decode on a worker, never the UI thread; a name that does not
        /// exist decodes to nothing; the launch still writes its own list for the next one.
        /// </summary>
        internal static readonly IReadOnlyList<Request> StockList = new Request[]
        {
            new("o", "features/remote_control.png", 512), new("o", "Cards/spotlight.png", 192),
            new("o", "nav/door_studio.png", 128), new("o", "nav/door_studio.png", 12),
            new("o", "features/brain_drain.png", 192), new("o", "features/takeover.png", 192),
            new("o", "features/mandatory_videos.png", 192), new("o", "features/Phrase_Lock.png", 192),
            new("o", "features/lab_aimemory_hero.png", 192), new("o", "features/awareness.png", 192),
            new("o", "features/awareness.png", 480),
            new("o", "nav/door_home.png", 128), new("o", "nav/door_companion.png", 128), new("o", "nav/door_play.png", 128),
            new("o", "nav/door_social.png", 128), new("o", "nav/door_you.png", 128), new("o", "nav/door_library.png", 128),
            new("o", "nav/door_settings.png", 128),
            new("o", "features/flash.png", 768), new("o", "features/subliminal.png", 768), new("o", "features/bouncing_text.png", 768),
            new("o", "features/Bubble_pop.png", 768), new("o", "features/Phrase_Lock.png", 768), new("o", "features/deeper_editor.png", 768),
            new("o", "features/mysterybox.png", 768), new("o", "features/vault.png", 1024), new("o", "features/mandatory_videos.png", 768),
            new("o", "features/Bubble_count.png", 768), new("o", "features/spiral_overlay.png", 768), new("o", "features/Pink_filter.png", 768),
            new("o", "features/Mind_Wipers.png", 768), new("o", "features/brain_drain.png", 768),
            new("o", "avatar_pose1.png", null), new("o", "avatar_pose2.png", null), new("o", "avatar_pose3.png", null), new("o", "avatar_pose4.png", null),
            new("o", "features/backroom.png", 640), new("o", "features/tc.png", 640), new("o", "features/piecebypiece.png", 640),
            new("o", "features/race.png", 640), new("o", "features/race_classic.png", 640), new("o", "features/deeper_editor.png", 640),
            new("o", "features/loom.png", 640), new("o", "features/dtrh.png", 640), new("o", "features/arcademy.png", 640),
            new("o", "features/goon_game_tile.png", 640), new("o", "features/vr.png", 640), new("o", "features/lab_quiz_hero.png", 640),
        };

        /// <summary>Reads last launch's list and starts decoding it; records this launch's loads. With no list file,
        /// <paramref name="whenMissing"/> (App passes <see cref="StockList"/>) is decoded instead.
        /// Returns the decode task (tests), or null when there was nothing to prewarm.</summary>
        internal static Task? Start(string manifestPath, Func<Request, string?> overrideOf, Func<Request, string?, Bitmap?> load,
            IReadOnlyList<Request>? whenMissing = null)
        {
            Volatile.Write(ref _recorded, new ConcurrentDictionary<Request, int>());
            var list = Read(manifestPath);
            if (list.Count == 0 && whenMissing != null && !File.Exists(manifestPath))
                list = whenMissing.Distinct().Take(MaxEntries).ToList();
            if (list.Count == 0) return null;
            var warm = new ConcurrentDictionary<(Request, string?), Lazy<Bitmap?>>();
            var queue = new List<Lazy<Bitmap?>>();
            foreach (var r in list)
            {
                string? ov;
                try { ov = overrideOf(r); } catch { continue; }
                var lazy = new Lazy<Bitmap?>(() =>
                {
                    var bmp = load(r, ov);
                    if (Volatile.Read(ref _warm) is null)
                    {
                        bmp?.Dispose();
                        return null;
                    }
                    return bmp;
                }, LazyThreadSafetyMode.ExecutionAndPublication);
                if (warm.TryAdd((r, ov), lazy)) queue.Add(lazy);
            }
            Volatile.Write(ref _warm, warm);
            var workers = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);
            Log.Information("[StartupArt] prewarming {Count} startup images on {Workers} threads", queue.Count, workers);
            return Task.Run(() => Parallel.ForEach(queue, new ParallelOptions { MaxDegreeOfParallelism = workers }, lazy =>
            {
                if (Volatile.Read(ref _warm) is null) return;   // startup is over: nobody will take it
                try { _ = lazy.Value; }
                catch (Exception ex) { Log.Debug("[StartupArt] prewarm decode failed: {E}", ex.Message); }
            }));
        }

        /// <summary>The prewarmed result for this load. False when there is no entry (no prewarm, not listed,
        /// already taken, or the override moved): the caller decodes as before.</summary>
        internal static bool Take(Request r, string? overridePath, out Bitmap? art)
        {
            if (Volatile.Read(ref _recorded) is { } rec) rec.TryAdd(r, Interlocked.Increment(ref _order));
            art = null;
            if (Volatile.Read(ref _warm) is not { } warm || !warm.TryRemove((r, overridePath), out var lazy)) return false;
            try { art = lazy.Value; return true; }
            catch (Exception ex) { Log.Debug("[StartupArt] prewarmed load failed: {E}", ex.Message); return false; }
        }

        // A switch or content replacement can change an override at the same path.
        internal static void InvalidateOverrides() => DisposeUntaken(Interlocked.Exchange(ref _warm, null));

        /// <summary>Startup is over: write this launch's list for the next one and dispose what was not taken.</summary>
        internal static void Finish(string manifestPath)
        {
            var left = Interlocked.Exchange(ref _warm, null);
            var rec = Interlocked.Exchange(ref _recorded, null);
            if (left is { Count: > 0 })
            {
                Log.Debug("[StartupArt] {Count} prewarmed images were not asked for", left.Count);
                DisposeUntaken(left);
            }
            if (rec is null || rec.IsEmpty)
            {
                Platform.MemoryTrim.Trim("startup-finish");
                return;
            }
            try
            {
                var list = rec.OrderBy(kv => kv.Value).Take(MaxEntries)
                    .Select(kv => new Entry { K = kv.Key.Kind, N = kv.Key.Name, W = kv.Key.Width }).ToList();
                Directory.CreateDirectory(Path.GetDirectoryName(manifestPath)!);
                var tmp = manifestPath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(list));
                File.Move(tmp, manifestPath, overwrite: true);
            }
            catch (Exception ex) { Log.Debug("[StartupArt] could not save the startup list: {E}", ex.Message); }
            Platform.MemoryTrim.Trim("startup-finish");
        }

        private static void DisposeUntaken(ConcurrentDictionary<(Request, string?), Lazy<Bitmap?>>? leftover)
        {
            if (leftover == null) return;
            foreach (var lazy in leftover.Values)
            {
                if (!lazy.IsValueCreated) continue;
                try { lazy.Value?.Dispose(); }
                catch { }
            }
        }

        internal static List<Request> Read(string manifestPath)
        {
            try
            {
                if (!File.Exists(manifestPath)) return new();
                var entries = JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(manifestPath)) ?? new();
                return entries.Where(e => e.K is "o" or "b" && !string.IsNullOrWhiteSpace(e.N) && e.W is null or (> 0 and <= 8192))
                    .Select(e => new Request(e.K!, e.N!, e.W)).Distinct().Take(MaxEntries).ToList();
            }
            catch (Exception ex) { Log.Debug("[StartupArt] startup list unreadable, ignored: {E}", ex.Message); return new(); }
        }

        private sealed class Entry
        {
            public string? K { get; set; }
            public string? N { get; set; }
            public int? W { get; set; }
        }
    }
}
