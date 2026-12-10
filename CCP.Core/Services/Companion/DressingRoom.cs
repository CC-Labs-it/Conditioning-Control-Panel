using System;
using System.IO;
using System.Linq;

namespace ConditioningControlPanel.Services.Companion
{
    /// <summary>
    /// The 3D companion's dressing room, step one (owner 2026-12-08: live try-on inside the panel's counter sheet,
    /// nothing bought, owned or saved, the tube never changed). Pure rules: where her files are, which of them the page
    /// may load, and when the door on the tube shows.
    /// <para>Her model, hair, clothes, clips and their indexes are bought or derived and are never in the repo. The app
    /// ships them only inside her encrypted pack (<see cref="Avatar3dPack"/>, its <c>room/</c>), served decrypted by the
    /// head's asset server. <see cref="FilesVariable"/> is a developer override that points a private build at her
    /// plain folder instead; without the pack or the override (a build without her source), or with a folder that
    /// lacks <c>manifest.json</c> or <c>avatar.glb</c>, there is no door and the page says the files are not installed.</para>
    /// </summary>
    public static class DressingRoom
    {
        /// <summary>Developer override: a plain folder holding <c>manifest.json</c> and <c>avatar.glb</c>, read instead of the pack.</summary>
        public const string FilesVariable = "CCP_AVATAR3D_FILES";

        /// <summary>The page, under the app's web root.</summary>
        public const string PagePath = "dressing/room/index.html";

        /// <summary>The URL prefix the page reads her files under (the page's <c>../build/</c>).</summary>
        public const string FilesPrefix = "dressing/build/";

        /// <summary>Reads <see cref="FilesVariable"/> (a seam: tests swap it).</summary>
        public static Func<string?> FilesSetting { get; set; } = () => Environment.GetEnvironmentVariable(FilesVariable);

        /// <summary>Her files' folder, or null when it is not set or not a complete install.</summary>
        public static string? FilesFolder() => Installed(FilesSetting());

        /// <summary><paramref name="folder"/>, full, when it holds her manifest and model; else null.</summary>
        public static string? Installed(string? folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) return null;
            try
            {
                var full = Path.GetFullPath(folder.Trim());
                return File.Exists(Path.Combine(full, "manifest.json")) && File.Exists(Path.Combine(full, "avatar.glb")) ? full : null;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException) { return null; }
        }

        private static readonly string[] Folders = { "hair", "wear", "anims", "sfx", "shop" };   // shop: her pieces' Prize Counter pictures
        private static readonly string[] FileTypes = { ".glb", ".json", ".jpg", ".jpeg", ".png", ".webp", ".ktx2", ".mp3" };

        /// <summary>
        /// Whether the page may load <paramref name="relative"/> (a path under <see cref="FilesPrefix"/>): the manifest,
        /// the model, and model, texture, index and sound files inside her hair, wear, clip and sound folders. Never a
        /// folder listing, a hidden or parent segment, or anything else in that folder (her tube renders and work files).
        /// </summary>
        public static bool Serves(string? relative)
        {
            if (string.IsNullOrEmpty(relative) || relative.Contains('\\') || relative.Contains('\0') || relative.EndsWith('/')) return false;
            if (relative is "manifest.json" or "avatar.glb") return true;
            var parts = relative.Split('/');
            if (parts.Length < 2 || !Folders.Contains(parts[0], StringComparer.Ordinal)) return false;
            if (parts.Any(p => p.Length == 0 || p.StartsWith('.'))) return false;
            return FileTypes.Contains(Path.GetExtension(relative), StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The door on the tube: the 3D switch on (<see cref="RainV2Gate.On"/>), the active mod's V2 slot holding the 3D
        /// avatar (not Rain), the pill on 3D, and her files installed. Any one missing: no door, nothing loads.
        /// </summary>
        public static bool DoorOpen(bool gateOn, string? v2Folder, string? generation, bool filesInstalled)
            => gateOn && !string.IsNullOrEmpty(v2Folder) && !RainV2Gate.IsRainFolder(v2Folder)
               && AvatarGenerationRule.IsV2(generation) && filesInstalled;
    }
}
