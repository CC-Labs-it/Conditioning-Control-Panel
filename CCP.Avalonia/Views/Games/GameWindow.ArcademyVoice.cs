// The voiced trigger words: init.words, init.triggers and init.houseTriggers.
// WPF ArcademyHostService.cs:712-715 (one shuffle feeds both), :764 + :1377-1454 (BuildTriggers), :771 + :1238-1319
// (BuildHouseTriggers), :1326-1347 (BuildWords), :1352-1362 (ModAudioRoot), :279-301 (the clip origins).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Games;

internal sealed partial class GameWindow
{
    /// <summary>WPF ArcademyHostService.HouseWords (:1238), the page's core/vocab.js HOUSE_WORDS. The clip
    /// file is the word lowercased with spaces turned to underscores ("LET GO" -> let_go.mp3).</summary>
    internal static readonly string[] ArcademyHouseWords =
    {
        "FOCUS", "RELAX", "BREATHE", "LET GO", "SINK", "DEEPER", "DRIFT", "BLANK",
        "EMPTY", "LISTEN", "OBEY", "GOOD", "AGAIN", "STAY", "SMILE", "SOFTER",
        "MELT", "CALM", "DROP", "TRUST", "QUIET", "OPEN", "GIVE IN", "FLOAT",
    };

    /// <summary>The page's own folder (Resources/web/arcademy). Tests point it at a scratch tree.</summary>
    internal static Func<string> ArcademyWebRoot = () => Path.Combine(AppContext.BaseDirectory, "Resources", "web", "arcademy");

    /// <summary>The active mod's whisper folder (WPF ModAudioRoot :1352): resources/sounds/flashes_audio, or null.</summary>
    internal static string? ArcademyModAudioRoot()
    {
        try
        {
            var installed = CoreMods.ActiveModPackage?.InstalledPath;
            if (string.IsNullOrEmpty(installed)) return null;
            var root = Path.Combine(installed, "resources", "sounds", "flashes_audio");
            return Directory.Exists(root) ? root : null;
        }
        catch { return null; }
    }

    /// <summary>WPF BuildWords (:1326): the ENABLED SubliminalPool phrases, trimmed, one Fisher-Yates shuffle,
    /// at most 60. May be empty: the page then deals its house list.</summary>
    internal static string[] ArcademyWords(IDictionary<string, bool>? pool)
    {
        try
        {
            var active = pool?.Where(kv => kv.Value).Select(kv => kv.Key)
                .Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).ToList();
            if (active == null || active.Count == 0) return Array.Empty<string>();
            var rng = new Random();
            for (int i = active.Count - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                (active[i], active[j]) = (active[j], active[i]);
            }
            return active.Take(60).ToArray();
        }
        catch (Exception ex) { Log.Debug("[Arcademy] words unavailable: {E}", ex.Message); return Array.Empty<string>(); }
    }

    private static readonly object ArcademyStemsLock = new();
    private static (string Dir, string[] Stems)? _arcademySublimStems;

    /// <summary>WPF SublimStems (:1256): the house-word clips beside the page, cached per folder.</summary>
    private static string[] ArcademySublimStems()
    {
        var dir = Path.Combine(ArcademyWebRoot(), "assets", "sublim");
        lock (ArcademyStemsLock)
        {
            if (_arcademySublimStems is { } cached && cached.Dir == dir) return cached.Stems;
            string[] stems;
            try
            {
                stems = !Directory.Exists(dir) ? Array.Empty<string>()
                    : Directory.EnumerateFiles(dir, "*.mp3", SearchOption.TopDirectoryOnly)
                        .Select(f => Path.GetFileNameWithoutExtension(f) ?? string.Empty)
                        .Where(n => !string.IsNullOrWhiteSpace(n))
                        .OrderBy(n => n, StringComparer.Ordinal).ToArray();
            }
            catch (Exception ex) { Log.Debug("[Arcademy] house clips unavailable: {E}", ex.Message); stems = Array.Empty<string>(); }
            _arcademySublimStems = (dir, stems);
            return stems;
        }
    }

    /// <summary>WPF BuildHouseTriggers (:1295): one row per house word that has a clip, its url relative to the
    /// page (./assets/sublim/&lt;slug&gt;.mp3), audible only under SubAudioAudible. Listed either way.</summary>
    internal static object[] ArcademyHouseTriggers(bool audible)
    {
        try
        {
            var stems = ArcademySublimStems();
            if (stems.Length == 0) return Array.Empty<object>();
            var have = new HashSet<string>(stems, StringComparer.OrdinalIgnoreCase);
            var rows = new List<object>(ArcademyHouseWords.Length);
            foreach (var word in ArcademyHouseWords)
            {
                var slug = word.Trim().ToLowerInvariant().Replace(' ', '_');
                if (slug.Length == 0 || !have.Contains(slug)) continue;
                rows.Add(audible
                    ? (object)new { text = word, audio = "./assets/sublim/" + slug + ".mp3" }
                    : new { text = word, audio = (string?)null });
            }
            return rows.ToArray();
        }
        catch (Exception ex) { Log.Debug("[Arcademy] house triggers failed: {E}", ex.Message); return Array.Empty<object>(); }
    }

    /// <summary>WPF BuildTriggers (:1377): the same phrases as init.words with each one's whisper clip. Gated on
    /// SubAudioAudible; the active mod's folder first, then sub_audio: the player's own clips always, the bundled ones ONLY for a mod
    /// <see cref="ModAudioPolicy.UsesSharedSubAudio"/> allows (CCP Default and Locked never borrow them). Recorded
    /// clips only: a phrase with no clip is a text row and stays silent.</summary>
    internal static object[] ArcademyTriggers(string[] phrases, bool audible, string? modDir, string? defaultDir, bool borrowsBundled = true)
    {
        if (phrases == null || phrases.Length == 0) return Array.Empty<object>();
        var rows = new List<object>(phrases.Length);
        foreach (var text in phrases)
        {
            string? url = null;
            if (audible)
            {
                try { url = ArcademyTriggerAudioUrl(text, modDir, defaultDir, borrowsBundled); }
                catch (Exception ex) { Log.Debug("[Arcademy] clip resolve failed for a {N}-char phrase: {E}", (text ?? "").Length, ex.Message); }
            }
            rows.Add(url != null ? (object)new { text, audio = url } : new { text, audio = (string?)null });
        }
        return rows.ToArray();
    }

    /// <summary>The init rows for this machine: the mod folder and the shared sub_audio folder the page server
    /// answers at /ccp.modaudio/ and /ccp.subaudio/ (WPF's ccp.modaudio and ccp.subaudio virtual hosts).</summary>
    private object[] ArcademyInitTriggers(string[] phrases, bool audible)
    {
        string? modDir = audible ? ArcademyModAudioRoot() : null;
        string? defaultDir = null;
        if (audible)
        {
            try { defaultDir = (_server ?? Server()).SubAudioRoot(); }
            catch (Exception ex) { Log.Debug("[Arcademy] sub_audio folder unavailable: {E}", ex.Message); }
        }
        return ArcademyTriggers(phrases, audible, modDir, defaultDir, ModAudioPolicy.UsesSharedSubAudio(CoreMods.ActiveModId));
    }

    private static readonly string[] ArcademySubAudioExts = { ".mp3", ".wav", ".ogg" };

    /// <summary>WPF ResolveTriggerAudioUrl (:1410): exact name against the case and apostrophe variants, then a
    /// case-insensitive scan; the mod folder wins. A phrase holding a path separator never names a file directly.</summary>
    internal static string? ArcademyTriggerAudioUrl(string text, string? modDir, string? defaultDir, bool borrowsBundled = true)
    {
        var clean = (text ?? string.Empty).Trim();
        if (clean.Length == 0) return null;
        bool plain = clean.IndexOfAny(new[] { '/', '\\', '\0' }) < 0;
        var variants = new[]
        {
            clean, clean.ToUpperInvariant(), clean.ToLowerInvariant(),
            clean.Replace('’', '\''), clean.Replace('\'', '’'), clean.ToUpperInvariant().Replace('’', '\''),
        };
        var exts = new[] { ".mp3", ".wav", ".ogg", ".MP3", ".WAV", ".OGG" };
        foreach (var (dir, host) in new[] { (modDir, WebAssetServer.ModAudioHost), (defaultDir, ConditioningControlPanel.Services.PieceByPiece.PbpWhisperClips.SubAudioHost) })
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
            // Clips are matched by name, so a phrase named like a bundled clip can only find that one here.
            if (dir == defaultDir && !ModAudioPolicy.MayPlayFromShared(borrowsBundled, clean + ".mp3")) continue;
            if (plain)
                foreach (var v in variants)
                    foreach (var ext in exts)
                    {
                        var p = Path.Combine(dir, v + ext);
                        if (File.Exists(p)) return ArcademyAudioUrl(host, Path.GetFileName(p));
                    }
            try
            {
                var norm = clean.ToUpperInvariant().Replace('’', '\'');
                foreach (var f in Directory.GetFiles(dir))
                {
                    if (Array.IndexOf(ArcademySubAudioExts, Path.GetExtension(f).ToLowerInvariant()) < 0) continue;
                    if (Path.GetFileNameWithoutExtension(f).ToUpperInvariant().Replace('’', '\'') == norm)
                        return ArcademyAudioUrl(host, Path.GetFileName(f));
                }
            }
            catch (Exception ex) { Log.Debug("[Arcademy] clip scan failed: {E}", ex.Message); }
        }
        return null;
    }

    /// <summary>WPF ToAudioUrl (:1453) on this head's page server: root-relative, so the page's own cookie and
    /// origin cover it and shell/audio.js can route it through the mixer graph.</summary>
    internal static string ArcademyAudioUrl(string host, string fileName) => "/" + host + "/" + Uri.EscapeDataString(fileName);
}
