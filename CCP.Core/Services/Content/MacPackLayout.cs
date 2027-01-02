using System;
using System.IO;

namespace ConditioningControlPanel.Services;

/// <summary>Recognition of the two apphost paths and Windows-authored content manifests on macOS.</summary>
internal static class MacPackLayout
{
    internal static string InstallRoot(string appBase)
    {
        if (string.IsNullOrEmpty(appBase)) return appBase;
        var host = new DirectoryInfo(appBase);
        if (host.Name != "MacOS" || host.Parent is not { Name: "Contents" } contents ||
            contents.Parent?.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase) != true) return appBase;

        var resources = Path.Combine(contents.FullName, "Resources");
        if (!File.Exists(Path.Combine(contents.FullName, "Info.plist")) ||
            !File.Exists(Path.Combine(resources, "CCP.Avalonia.dll"))) return appBase;
        return resources + Path.DirectorySeparatorChar;
    }

    // CcpmodArchive already folds Windows separators during extraction. Use the same
    // spelling to check stamps and find nested targets without accepting a drive or parent hop.
    internal static string? RelativePath(string entry)
    {
        var path = entry.Replace('\\', '/').TrimEnd('/');
        if (path.Length == 0 || path.Contains(':') || path.Contains('\0')) return null;
        foreach (var part in path.Split('/'))
            if (part is "" or "." or "..") return null;
        return path.Replace('/', Path.DirectorySeparatorChar);
    }

    // A pointer-only CI checkout can leave tiny text files with the right media extensions.
    // Avoid letting one mask a real clip in the downloaded tree or count toward a full install.
    internal static bool HasPayload(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length == 0) return false;
            if (file.Length > 1024) return true;
            ReadOnlySpan<byte> prefix = "version https://git-lfs.github.com/spec/v1"u8;
            if (file.Length < prefix.Length) return true;
            Span<byte> header = stackalloc byte[prefix.Length];
            using var stream = file.OpenRead();
            stream.ReadExactly(header);
            return !header.SequenceEqual(prefix);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static bool HasLoosePayload(string directory)
    {
        if (!Directory.Exists(directory)) return false;
        // Never follow symlinks out of a content tree or count Finder metadata as a pack.
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System,
            IgnoreInaccessible = true
        };
        foreach (var file in Directory.EnumerateFiles(directory, "*", options))
            if (!Path.GetFileName(file).StartsWith('.') && HasPayload(file)) return true;
        return false;
    }

    internal static string Resolve(string? installed, string? downloaded, string fallback)
    {
        if (installed != null && HasPayload(installed)) return installed;
        if (downloaded != null && HasPayload(downloaded)) return downloaded;
        // Prefer a missing path for the caller's normal File.Exists guard. Never
        // present an existing placeholder as a readable clip when both copies are empty.
        if (installed != null && !File.Exists(installed)) return installed;
        if (downloaded != null && !File.Exists(downloaded)) return downloaded;
        return installed == null && downloaded == null ? fallback : string.Empty;
    }

    internal static bool HasArchive(string root, string entry) =>
        RelativePath(entry) is { } rel && rel.EndsWith(".ccpmod", StringComparison.OrdinalIgnoreCase) &&
        HasPayload(Path.Combine(root, rel));
}
