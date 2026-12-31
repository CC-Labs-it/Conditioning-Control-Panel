using System;
using System.Collections.Generic;
using ConditioningControlPanel.Models;

namespace ConditioningControlPanel.Services
{
    /// <summary>
    /// Which mods may use which shared, themed audio (owner pivot 2026-09-25: CCP Default is a plain,
    /// gender-neutral mod with classic triggers only). Pure, so the rules are unit tested in one place
    /// and every caller asks the same question.
    ///
    /// <para><b>Shared whisper clips</b> (<c>Resources/sub_audio</c>): all 21 are Bambi-voiced. Built-in
    /// mods have no <c>InstalledPath</c>, so Bambi Sleep and Sissy Hypno get their trigger audio from
    /// this bundled folder and nowhere else; it stays in the box for them. CCP Default (and an unknown
    /// mod id, which at boot means the default) never falls back to those 21, so a CCP Default player
    /// who types GOOD GIRL gets text only. A clip the player adds to that folder themselves is theirs
    /// and plays under every mod (<see cref="IsBundledSubAudio"/>, ccp-bugs #1902).</para>
    ///
    /// <para><b>Baseline flash voice</b> (the <c>audio-base</c> pack, <c>Resources/sounds/flashes_audio</c>):
    /// only Bambi Sleep plays it (<see cref="Companion.CompanionContentResolver.OwnsBaselineVoiceLines"/>),
    /// so only Bambi Sleep fetches it.</para>
    /// </summary>
    public static class ModAudioPolicy
    {
        /// <summary>True when the mod may fall back to the bundled <c>Resources/sub_audio</c> clips.</summary>
        public static bool UsesSharedSubAudio(string? modId)
        {
            if (string.IsNullOrWhiteSpace(modId)) return false;
            return !string.Equals(modId, BuiltInMods.CCPDefaultId, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(modId, BuiltInMods.LockedId, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The names (no extension) of the Bambi-voiced clips the app ships in
        /// <c>Resources/sub_audio</c> (<c>Assets/sub_audio</c> in the repo; a test pins this list to that
        /// folder). Any other file a player drops in that folder is their own clip (ccp-bugs #1902).</summary>
        private static readonly HashSet<string> BundledSubAudioNames = new(StringComparer.Ordinal)
        {
            "BAMBI CUM AND COLLAPSE", "BAMBI DOES AS SHE'S TOLD", "BAMBI FREEZE", "BAMBI RESET",
            "BAMBI SLEEP", "BAMBI UNIFORM LOCK", "BIMBO DOLL", "COCK TURNS MY BRAIN OFF", "COCK ZOMBIE NOW",
            "DONT THINK SILLY", "DROP FOR COCK", "GIGGLETIME", "GOOD GIRL", "GOOD GIRLS DONT THINK",
            "I CANT RESIST MY TRIGGERS", "JUST OBEY", "PRIMPED AND PAMPERED", "SNAP AND FORGET",
            "THERES NO NEED TO THINK", "TURN YOUR BRAIN OFF", "ZAP COCK DRAIN OBEY",
        };

        /// <summary>True when the file is one of the bundled Bambi-voiced clips (matched by name, any
        /// case or extension, either apostrophe). A mod that may not borrow them
        /// (<see cref="UsesSharedSubAudio"/> false) still plays a player's own clip from the same folder,
        /// never one of these.</summary>
        public static bool IsBundledSubAudio(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            var name = System.IO.Path.GetFileNameWithoutExtension(path.Trim())
                .ToUpperInvariant().Replace("\u2019", "'");
            return BundledSubAudioNames.Contains(name);
        }

        /// <summary>May this mod play this file from the shared folder? The player's own clips always, the bundled
        /// ones only where <see cref="UsesSharedSubAudio"/> allows.</summary>
        public static bool MayPlayFromShared(bool borrows, string? path) => borrows || !IsBundledSubAudio(path);

        /// <summary>The bundled clip names, for the test that pins them to the shipped folder.</summary>
        internal static IReadOnlyCollection<string> BundledSubAudioClipNames => BundledSubAudioNames;

        /// <summary>True when the mod plays the baseline flash voice, so the <c>audio-base</c> pack
        /// is worth downloading for it. An unknown id fetches nothing: the settings default is CCP
        /// Default and a real session lands on a concrete id.</summary>
        public static bool UsesBaselineVoicePack(string? modId)
            => string.Equals(modId, BuiltInMods.BambiSleepId, StringComparison.OrdinalIgnoreCase);

        /// <summary>True when speech bubbles must not play the canned giggle1-8 SFX. Bambi Sleep has
        /// real voiceline barks (the giggle read as cheap next to them); CCP Default is gender-neutral
        /// and the giggle is feminine-coded.</summary>
        public static bool SuppressesGiggleSfx(string? modId)
        {
            if (string.IsNullOrWhiteSpace(modId)) return false;
            if (string.Equals(modId, BuiltInMods.CCPDefaultId, StringComparison.OrdinalIgnoreCase)) return true;
            return modId.Contains("bambi", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The themed built-in awareness presets and the mods they belong to. A preset not
        /// listed here (trance, any custom preset) shows under every mod.</summary>
        private static readonly Dictionary<string, string[]> PresetHomeMods = new(StringComparer.OrdinalIgnoreCase)
        {
            ["builtin.bimbo"] = new[] { BuiltInMods.BambiSleepId, BuiltInMods.SissyHypnoId },
            // No pet-play mod exists; its "good boy / good girl" lines sit closest to the two
            // feminising mods. Owner call if a different home is wanted.
            ["builtin.puppy"] = new[] { BuiltInMods.BambiSleepId, BuiltInMods.SissyHypnoId },
            ["builtin.chastity"] = new[] { BuiltInMods.LockedId },
        };

        /// <summary>
        /// True when the awareness preset card should show under the active mod. A themed preset shows
        /// only under its own mods, except that one the player already has ON always stays visible
        /// (hiding it would leave its triggers running with no card to switch them off), as does one the
        /// player has had on before (<c>KeywordTriggerPreset.EverEnabled</c>, ccp-bugs #2022), and a
        /// user-installed third-party mod keeps the whole library as before.
        /// </summary>
        public static bool AwarenessPresetVisible(string? presetId, string? modId, bool installed, bool modIsBuiltIn)
        {
            if (string.IsNullOrEmpty(presetId)) return true;
            if (!PresetHomeMods.TryGetValue(presetId, out var homes)) return true;
            if (installed) return true;
            if (!string.IsNullOrWhiteSpace(modId) && !modIsBuiltIn) return true;
            if (string.IsNullOrWhiteSpace(modId)) return false;
            return Array.Exists(homes, h => string.Equals(h, modId, StringComparison.OrdinalIgnoreCase));
        }
    }
}
