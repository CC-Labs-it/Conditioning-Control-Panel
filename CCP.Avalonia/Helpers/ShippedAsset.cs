using System;
using System.IO;
using Avalonia.Platform;

namespace ConditioningControlPanel.Avalonia.Helpers
{
    /// <summary>
    /// Resolves shipped runtime art and media from loose <c>Resources/</c> next to the executable
    /// first, falling back to embedded <c>avares://CCP.Avalonia/Resources/</c> assets when present.
    /// Keeps large media out of the compiled assembly so unused packs do not bloat DLL memory maps.
    /// The 3D companion's two folders (<c>avatar3d_emotes/</c>, <c>avatar3d_tube/</c>) are answered by her encrypted pack
    /// alone (<see cref="Avatar3dShipped"/>): a loose or embedded copy of them is never read.
    /// </summary>
    internal static class ShippedAsset
    {
        private const string AvaresPrefix = "avares://CCP.Avalonia/";
        private const string ResourcesPrefix = "Resources/";

        /// <summary>
        /// Normalizes a Resources-relative path or <c>avares://CCP.Avalonia/Resources/...</c> URI.
        /// Rejects empty values, traversal segments, and rooted file paths.
        /// </summary>
        internal static string? NormalizeRelative(string? pathOrUri)
        {
            if (string.IsNullOrWhiteSpace(pathOrUri)) return null;
            var s = pathOrUri.Trim().Replace('\\', '/');
            if (s.StartsWith(AvaresPrefix, StringComparison.OrdinalIgnoreCase))
                s = s.Substring(AvaresPrefix.Length);
            else if (s.Contains("://", StringComparison.Ordinal))
                return null;
            if (s.StartsWith('/'))
            {
                if (!s.StartsWith("/" + ResourcesPrefix, StringComparison.OrdinalIgnoreCase))
                    return null;
                s = s.Substring(1);
            }
            if (s.Length >= 2 && s[1] == ':') return null;
            if (s.StartsWith(ResourcesPrefix, StringComparison.OrdinalIgnoreCase))
                s = s.Substring(ResourcesPrefix.Length);
            s = s.TrimStart('/');
            if (s.Length == 0 || s.Contains("..") || Path.IsPathRooted(s)) return null;
            return s;
        }

        internal static string? TryResolveDiskPath(string? pathOrUri)
        {
            var rel = NormalizeRelative(pathOrUri);
            if (rel == null || Avatar3dShipped.Owns(rel)) return null;
            var full = Path.Combine(AppContext.BaseDirectory, "Resources", rel.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(full) ? full : null;
        }

        internal static Uri? ToAvaresUri(string? pathOrUri)
        {
            var rel = NormalizeRelative(pathOrUri);
            return rel == null ? null : new Uri($"{AvaresPrefix}{ResourcesPrefix}{rel}", UriKind.Absolute);
        }

        internal static bool Exists(string? pathOrUri)
        {
            var rel = NormalizeRelative(pathOrUri);
            if (rel == null) return false;
            if (Avatar3dShipped.Owns(rel)) return Avatar3dShipped.Exists(rel);
            if (TryResolveDiskPath(rel) != null) return true;
            var uri = ToAvaresUri(rel);
            return uri != null && AssetLoader.Exists(uri);
        }

        internal static Stream? TryOpen(string? pathOrUri)
        {
            var rel = NormalizeRelative(pathOrUri);
            if (rel == null) return null;
            if (Avatar3dShipped.Owns(rel)) return Avatar3dShipped.TryOpen(rel);
            if (TryResolveDiskPath(rel) is { } disk)
                return File.OpenRead(disk);
            var uri = ToAvaresUri(rel);
            return uri != null && AssetLoader.Exists(uri) ? AssetLoader.Open(uri) : null;
        }

        internal static Stream Open(string pathOrUri) =>
            TryOpen(pathOrUri) ?? throw new FileNotFoundException($"Shipped asset not found: {pathOrUri}", pathOrUri);

        internal static Uri? ResolveUri(string? pathOrUri)
        {
            var rel = NormalizeRelative(pathOrUri);
            if (rel == null) return null;
            if (Avatar3dShipped.Owns(rel)) return Avatar3dShipped.ResolveUri(rel);
            if (TryResolveDiskPath(rel) is { } disk)
                return new Uri(disk, UriKind.Absolute);
            var uri = ToAvaresUri(rel);
            return uri != null && AssetLoader.Exists(uri) ? uri : null;
        }
    }
}
