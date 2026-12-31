using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Companion;
using ConditioningControlPanel.Services.Content;

namespace ConditioningControlPanel.Services.Flash
{
    /// <summary>
    /// The clip a flash speaks: WPF FlashService.GetNextSound / BuildVoiceLinePool /
    /// IsCompanionVoiceSilenced / PlaySound's volume curve (Services/Flash/FlashService.cs:4410,
    /// :4449, :4485). Recorded clips only: a pool with nothing in it stays silent, never synthetic.
    ///
    /// <para>The folder is the active mod's voice-line channel (<see cref="ModCompanionContent"/>),
    /// which already applies <see cref="CompanionContentResolver.OwnsBaselineVoiceLines"/>: only the
    /// mods whose voice the shared library is may speak with it (ModAudioPolicy). Both content roots
    /// of the winning rung are merged, as WPF's ContentLocator.EnumerateFiles does, and the phrase
    /// library's Removed/Disabled ids filter every file. Custom VoiceLine phrases with audio join.</para>
    /// </summary>
    internal static class FlashVoicePool
    {
        internal static readonly string[] Extensions = { ".mp3", ".wav", ".ogg" };

        private static readonly object Lock = new();
        private static readonly Random Rng = new();
        private static Queue<string> _queue = new();

        /// <summary>A mod switch drops the shuffled cycle: the queue holds the OLD mod's clips, so
        /// without this a switch kept speaking them (Infection Control's lines under CCP Default,
        /// which has no voice) until the cycle ran dry - an engine restart did not help. WPF never
        /// cleared its _soundQueue on a switch either; the port does it on purpose.</summary>
        static FlashVoicePool()
        {
            CoreMods.ModChanged += (_, _) => Reset();
        }

        /// <summary>Pool builder (tests swap it).</summary>
        internal static Func<AppSettings?, List<string>> Build = BuildPool;

        /// <summary>The next clip of a shuffled cycle, or null when the pool is empty.</summary>
        internal static string? Next(AppSettings? s)
        {
            lock (Lock)
            {
                if (_queue.Count == 0)
                {
                    var files = Build(s);
                    if (files.Count == 0) return null;
                    _queue = new Queue<string>(files.OrderBy(_ => Rng.Next()));
                }
                return _queue.Count > 0 ? _queue.Dequeue() : null;
            }
        }

        /// <summary>WPF ClearFileCache: the next flash rebuilds the pool (mod switch, asset change).</summary>
        internal static void Reset()
        {
            lock (Lock) _queue = new Queue<string>();
        }

        /// <summary>WPF PlaySound's curve: gentler, 5% floor on the curve (never on mute), x0.85.</summary>
        internal static float Volume(int masterPercent)
        {
            var v = masterPercent / 100.0f;
            return v <= 0f ? 0f : Math.Max(0.05f, (float)Math.Pow(v, 1.5)) * 0.85f;
        }

        internal static List<string> BuildPool(AppSettings? s)
        {
            // WPF CompanionPhraseService.cs:398/:430-455 seeds the catalogue and migrates
            // positional exclusions before filtering; recursive extras do not change its indices.
            var catalogue = CompanionVoiceLines.GetFiles();
            if (s != null && CompanionVoiceLines.MigrateLegacyIds(s, catalogue)) CoreSettings.Save();
            var pool = new List<string>();
            var removed = s?.RemovedPhraseIds ?? new HashSet<string>();
            var disabled = s?.DisabledPhraseIds ?? new HashSet<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddEnabled(string file)
            {
                if (!seen.Add(Path.GetFileName(file))) return;
                var id = CompanionPhraseIds.VoiceLineId(file);
                if (!removed.Contains(id) && !disabled.Contains(id)) pool.Add(file);
            }
            foreach (var file in catalogue) AddEnabled(file);
            foreach (var dir in VoiceDirs())
            {
                IEnumerable<string> files;
                try { files = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).ToList(); }
                catch { continue; }
                foreach (var f in files)
                {
                    if (!Extensions.Contains(Path.GetExtension(f).ToLowerInvariant())) continue;
                    AddEnabled(f);
                }
            }

            // WPF GetEnabledVoiceLineFiles: custom VoiceLine phrases that carry a recorded clip.
            var customDir = Path.Combine(AppContext.BaseDirectory, "Resources", "sounds", "companion_audio");
            foreach (var c in s?.CustomCompanionPhrases ?? new List<CustomCompanionPhrase>())
            {
                if (c.Category != CompanionPhraseIds.VoiceLineCategory || !c.Enabled || CompanionPhrase.BareFileName(c.AudioFileName) is not { } name) continue;
                var full = Path.Combine(customDir, name);
                if (File.Exists(full)) pool.Add(full);
            }
            return pool;
        }

        /// <summary>The existing folders of the winning voice-line rung: a packaged mod's own folder
        /// alone, else every existing candidate of the same source (install dir + content pack).</summary>
        private static IEnumerable<string> VoiceDirs()
        {
            string? modId = null, installedPath = null;
            try
            {
                modId = CoreMods.ActiveModIdProvider?.Invoke();
                installedPath = CoreMods.ActiveModPackageProvider?.Invoke()?.InstalledPath;
            }
            catch { }
            string install = "", content = "";
            try { install = ContentLocator.InstallRoot; } catch { }
            try { content = ContentLocator.ContentRoot; } catch { }
            var candidates = CompanionContentResolver.Candidates(CompanionChannel.VoiceLines, modId, installedPath, install, content);
            var hit = candidates.FirstOrDefault(c => SafeDirExists(c.Path));
            if (hit.Path == null) return Array.Empty<string>();
            return candidates.Where(c => c.Source == hit.Source || (IsPerMod(c.Source) && IsPerMod(hit.Source)))
                .Select(c => c.Path).Where(SafeDirExists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static bool IsPerMod(CompanionContentSource s) =>
            s is CompanionContentSource.ModInstallDir or CompanionContentSource.ModContentPack;

        private static bool SafeDirExists(string? p)
        {
            try { return !string.IsNullOrEmpty(p) && Directory.Exists(p); } catch { return false; }
        }
    }
}
