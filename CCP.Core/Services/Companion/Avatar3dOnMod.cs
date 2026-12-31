using System;
using System.Collections.Generic;

namespace ConditioningControlPanel.Services.Companion
{
    /// <summary>
    /// Her 3D body on every mod (owner pick 2026-12-13, preview bug 31, "Offer her on every mod"). A mod whose emote
    /// registry row carries her V2 set (Bambi Sleep, Sissy Hypno, CCP Default) keeps it as before; any other mod (Circe's
    /// Lock, Dronification, Infection Control, a mod the player installed) gets her V2 set only once the player ticks it
    /// in the Customise window (<c>AppSettings.Mod3dCompanion</c>, off by default, so nobody's tube changes by itself).
    /// Everything that asks for the active mod's V2 slot (the tube and its Classic | 3D pill, the hanger door, the look
    /// bake, the Prize Counter's two tabs, the Customise window's still) reads <see cref="V2Folder"/>. Her own laughs
    /// ship for the mods that carry her; on a ticked mod she stays silent rather than borrowing a sound.
    /// </summary>
    public static class Avatar3dOnMod
    {
        /// <summary>The V2 folder the mod plays: its registry row when it has one, else her folder when the mod is ticked.</summary>
        public static string? V2Folder(string? registryFolder, string? modId, IReadOnlyDictionary<string, bool>? ticks, string herFolder)
            => !string.IsNullOrEmpty(registryFolder) ? registryFolder : Ticked(ticks, modId) ? herFolder : null;

        /// <summary>The Customise window offers the tick only for a mod with no V2 row of its own.</summary>
        public static bool Offered(string? registryFolder) => string.IsNullOrEmpty(registryFolder);

        /// <summary>Whether the player ticked her for <paramref name="modId"/>.</summary>
        public static bool Ticked(IReadOnlyDictionary<string, bool>? ticks, string? modId)
            => !string.IsNullOrWhiteSpace(modId) && ticks != null && ticks.TryGetValue(modId, out var on) && on;

        /// <summary>Keeps the tick (off removes the key, since off is the default).</summary>
        public static void Store(IDictionary<string, bool> ticks, string? modId, bool on)
        {
            if (string.IsNullOrWhiteSpace(modId)) return;
            if (on) ticks[modId] = true; else ticks.Remove(modId);
        }

        /// <summary>Her laughs keep quiet: on a mod that has her only by the tick (no clips of hers belong to it), and on
        /// a mod whose giggle sounds are off (<see cref="ModAudioPolicy.SuppressesGiggleSfx"/>).</summary>
        public static bool LaughsSilenced(string? modId, bool carriesHer)
            => !carriesHer || ModAudioPolicy.SuppressesGiggleSfx(modId);
    }
}
