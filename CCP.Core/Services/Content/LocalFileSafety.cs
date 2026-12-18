using System;
using System.IO;

namespace ConditioningControlPanel.Services;

internal static class LocalFileSafety
{
    internal static readonly StringComparer Paths = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    // Only a direct child may be removed. The root may itself be a user-selected junction.
    internal static bool IsPlainChild(string root, string path)
    {
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            return Paths.Equals(Path.GetDirectoryName(full), Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)))
                && !AssetFolderSafety.IsPersonalFolderRoot(full)
                && (File.GetAttributes(full) & FileAttributes.ReparsePoint) == 0;
        }
        catch { return false; }
    }

    internal static void Replace(string destination, Action<string> write)
    {
        var full = Path.GetFullPath(destination);
        var temp = Path.Combine(Path.GetDirectoryName(full)!, $".ccp-{Guid.NewGuid():N}.tmp");
        try
        {
            write(temp);
            File.Move(temp, full, overwrite: true);
        }
        finally { try { File.Delete(temp); } catch { } }
    }
}
