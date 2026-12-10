using System;
using System.IO;
using Avalonia.Platform;
using ConditioningControlPanel.Services.Companion;

namespace ConditioningControlPanel.Avalonia.Helpers
{
    /// <summary>
    /// Where the bought 3D companion's shipped files come from: only the encrypted pack in <c>Resources/avatar3d/</c>
    /// (Core <see cref="Avatar3dPack"/>), never a loose or embedded copy. <see cref="ShippedAsset"/> routes her two
    /// folders here (<c>avatar3d_emotes/</c> to the pack's <c>emotes/</c>, <c>avatar3d_tube/</c> to <c>tube/</c>), so the
    /// tube, the companion picker and the 3D tube read her the way they read every other shipped set. A build without her
    /// source has no pack: every lookup answers "missing" and the drawn tube with the classic avatar stays.
    /// <para>A file is decrypted into memory when it is opened (<see cref="Avatar3dPack.ReadToMemory"/>); nothing of hers
    /// is written to disk. Players take a <c>ccp-avatar3d:///</c> URI and open it through <see cref="OpenMedia"/>.</para>
    /// </summary>
    internal static class Avatar3dShipped
    {
        /// <summary>The URI scheme of a file inside the pack (<c>ccp-avatar3d:///emotes/idle.webp</c>).</summary>
        internal const string Scheme = "ccp-avatar3d";

        /// <summary>Her clip set's folder name in the emote registry and on the tube.</summary>
        internal const string EmotesFolder = "avatar3d_emotes";

        /// <summary>Her 3D tube layers' folder name.</summary>
        internal const string TubeFolder = "avatar3d_tube";

        private static readonly object Gate = new();
        private static string? _openedFrom;
        private static Avatar3dPack? _pack;

        /// <summary>The pack's folder (a seam: tests point it at a pack they built from tiny files).</summary>
        internal static Func<string> PackFolder { get; set; } = DefaultPackFolder;

        internal static string DefaultPackFolder() => Path.Combine(AppContext.BaseDirectory, "Resources", Avatar3dPack.FolderName);

        /// <summary>The shipped pack, opened once per folder; null when this build carries none.</summary>
        internal static Avatar3dPack? Pack
        {
            get
            {
                var folder = PackFolder();
                lock (Gate)
                {
                    if (!string.Equals(folder, _openedFrom, StringComparison.Ordinal))
                    {
                        _pack = Avatar3dPack.Open(folder);
                        _openedFrom = folder;
                    }
                    return _pack;
                }
            }
        }

        /// <summary>True for a Resources-relative path in one of her folders (it is answered by the pack alone).</summary>
        internal static bool Owns(string rel) => PackPath(rel) != null;

        /// <summary>Her shipped path's place in the pack, or null when the path is not one of hers.</summary>
        internal static string? PackPath(string? rel)
        {
            if (rel == null) return null;
            if (rel.StartsWith(EmotesFolder + "/", StringComparison.Ordinal)) return Avatar3dPack.EmotesPrefix + rel[(EmotesFolder.Length + 1)..];
            if (rel.StartsWith(TubeFolder + "/", StringComparison.Ordinal)) return Avatar3dPack.TubePrefix + rel[(TubeFolder.Length + 1)..];
            return null;
        }

        // ---- the look she wears (owner pick 2026-12-10, "local bake on close"): her tube clips baked on this PC for the
        // look she left the dressing room in, from that look's encrypted pack (Core Avatar3dLookCache). Only clips come
        // from it; a clip it lacks, emotes.json and clip_timing.json stay the shipped ones, so the tube's code paths
        // and timings do not change. Null = her start look: everything shipped.

        private static (string Hash, Avatar3dPack Pack)? _look;

        /// <summary>The look pack whose clips the tube plays now, or null for the shipped clips.</summary>
        internal static (string Hash, Avatar3dPack Pack)? Look { get { lock (Gate) return _look; } }

        /// <summary>Wear a baked look's clips (null = the shipped ones). The tube's next clip load picks them up.</summary>
        internal static void WearLook(string? hash, Avatar3dPack? pack)
        {
            lock (Gate) _look = hash != null && pack != null && Avatar3dLookHash.IsWellFormed(hash) ? (hash, pack) : null;
        }

        /// <summary>Prefix of a baked look's file in a <see cref="Scheme"/> URI: <c>look/&lt;hash&gt;/emotes/idle.webp</c>.</summary>
        internal const string LookUriPrefix = "look/";

        /// <summary>A shipped clip path's place in the worn look's pack, when that pack holds it.</summary>
        private static (Avatar3dPack Pack, string Path, string Hash)? LookFile(string? packPath)
        {
            if (packPath == null || !packPath.StartsWith(Avatar3dPack.EmotesPrefix, StringComparison.Ordinal)
                || !packPath.EndsWith(".webp", StringComparison.Ordinal) || Look is not { } look || !look.Pack.Has(packPath)) return null;
            return (look.Pack, packPath, look.Hash);
        }

        internal static bool Exists(string rel) => PackPath(rel) is { } p && Pack?.Has(p) == true;

        internal static Stream? TryOpen(string rel)
        {
            if (PackPath(rel) is not { } p) return null;
            if (LookFile(p) is { } lf) return lf.Pack.ReadToMemory(lf.Path);
            return Pack is { } pack && pack.Has(p) ? pack.ReadToMemory(p) : null;
        }

        internal static Uri? ResolveUri(string rel)
        {
            if (PackPath(rel) is not { } p || Pack?.Has(p) != true) return null;   // a clip the shipped set lacks never plays
            return LookFile(p) is { } lf
                ? new Uri($"{Scheme}:///{LookUriPrefix}{lf.Hash}/{p}", UriKind.Absolute)
                : new Uri($"{Scheme}:///{p}", UriKind.Absolute);
        }

        /// <summary>The pack folder of her recorded sounds (the dressing room's <c>sfx/</c>, shared with the tube's clips).</summary>
        internal const string SoundPrefix = Avatar3dPack.RoomPrefix + "sfx/";

        /// <summary>One of her recorded sounds (<paramref name="name"/> a plain <c>.mp3</c> name, Core
        /// <see cref="ClipSound.IsSoundName"/>), decrypted into memory; null when the name is not plain or the pack lacks it.</summary>
        internal static byte[]? ReadSound(string? name)
        {
            if (!ClipSound.IsSoundName(name) || Pack is not { } pack || !pack.Has(SoundPrefix + name)) return null;
            try { using var data = pack.ReadToMemory(SoundPrefix + name); return data.ToArray(); }
            catch (Exception ex) when (ex is IOException or System.Security.Cryptography.CryptographicException or UnauthorizedAccessException)
            { Serilog.Log.Debug(ex, "3D avatar sound {Name} could not be read", name); return null; }
        }

        /// <summary>The dressing room set is in the pack (its manifest and model).</summary>
        internal static bool HasRoom => Pack is { } pack
            && pack.Has(Avatar3dPack.RoomPrefix + "manifest.json") && pack.Has(Avatar3dPack.RoomPrefix + "avatar.glb");

        /// <summary>Opens a media URI the tube's players were given: a pack file, a file on disk or an avares asset.</summary>
        internal static Stream OpenMedia(Uri source)
        {
            if (string.Equals(source.Scheme, Scheme, StringComparison.OrdinalIgnoreCase))
            {
                var path = Uri.UnescapeDataString(source.AbsolutePath).TrimStart('/');
                if (path.StartsWith(LookUriPrefix, StringComparison.Ordinal))
                {
                    // a baked look's clip: from that look's pack while she wears it, else the shipped clip of that name
                    var rest = path[LookUriPrefix.Length..];
                    int slash = rest.IndexOf('/');
                    var hash = slash > 0 ? rest[..slash] : "";
                    path = slash > 0 ? rest[(slash + 1)..] : rest;
                    if (Look is { } look && look.Hash == hash && look.Pack.Has(path)) return look.Pack.ReadToMemory(path);
                }
                return Pack is { } pack && pack.Has(path) ? pack.ReadToMemory(path)
                    : throw new FileNotFoundException("Not in the 3D avatar pack", path);
            }
            return source.IsFile ? File.OpenRead(source.LocalPath) : AssetLoader.Open(source);
        }
    }
}
