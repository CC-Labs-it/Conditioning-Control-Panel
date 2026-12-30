using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.Companion.Rain;

namespace ConditioningControlPanel.Services.LocalLlm;

/// <summary>
/// Unpacks a verified <c>.zip</c>, <c>.whl</c> or <c>.tar.gz</c>. Anything that could leave the folder throws
/// <see cref="InvalidDataException"/> and what was written so far stays: extract into a folder you can throw away.
/// </summary>
public static class ArchiveExtractor
{
    public static async Task ExtractAsync(string archive, string folder, CancellationToken ct = default)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        Directory.CreateDirectory(root);
        // Links come last, so no entry of this archive is written through one of its own.
        var links = new List<(string Name, string Target)>();

        if (archive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || archive.EndsWith(".whl", StringComparison.OrdinalIgnoreCase))
        {
            using var zip = ZipFile.OpenRead(archive);
            foreach (var entry in zip.Entries)
            {
                var mode = (entry.ExternalAttributes >> 16) & 0xffff;
                if (entry.FullName.EndsWith('/')) { Directory.CreateDirectory(Destination(root, entry.FullName)); continue; }
                await using var data = entry.Open();
                if ((mode & 0xf000) == 0xa000) links.Add((entry.FullName, await new StreamReader(data).ReadToEndAsync(ct).ConfigureAwait(false)));
                else await WriteAsync(root, entry.FullName, data, mode, ct).ConfigureAwait(false);
            }
        }
        else if (archive.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
        {
            await using var file = File.OpenRead(archive);
            await using var gzip = new GZipStream(file, CompressionMode.Decompress);
            await using var tar = new TarReader(gzip);
            while (await tar.GetNextEntryAsync(cancellationToken: ct).ConfigureAwait(false) is { } entry)
            {
                switch (entry.EntryType)
                {
                    case TarEntryType.Directory: Directory.CreateDirectory(Destination(root, entry.Name)); break;
                    case TarEntryType.SymbolicLink: links.Add((entry.Name, entry.LinkName)); break;
                    case TarEntryType.RegularFile or TarEntryType.V7RegularFile:
                        await WriteAsync(root, entry.Name, entry.DataStream ?? Stream.Null, (int)entry.Mode, ct).ConfigureAwait(false);
                        break;
                    case TarEntryType.GlobalExtendedAttributes: break;
                    default: throw new InvalidDataException($"Archive entry '{entry.Name}' has unsupported type {entry.EntryType}.");
                }
            }
        }
        else throw new InvalidDataException("Only .zip, .whl and .tar.gz archives are supported.");

        var byRel = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, target) in links)
        {
            var path = Destination(root, name);
            var parent = Path.GetDirectoryName(path)!;
            if (!IsSafeLink(root, parent, target))
                throw new InvalidDataException($"Archive link '{name}' leaves the folder.");
            byRel[Path.GetRelativePath(root, path).Replace('\\', '/')] = target;
        }

        foreach (var (name, target) in links)
        {
            var path = Destination(root, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Delete(path);
            CreateLink(root, path, target, byRel);
        }
    }

    internal static bool IsSafeLink(string root, string parent, string target)
    {
        if (string.IsNullOrEmpty(target) || target.Contains('\\') || Path.IsPathRooted(target)) return false;
        // ".." only in front: after a linked folder it would climb from the folder behind that link.
        if (target.Split('/').SkipWhile(p => p == "..").Contains("..")) return false;
        var relParent = Path.GetRelativePath(root, parent).Replace('\\', '/');
        var combined = relParent == "." ? target : $"{relParent}/{target}";
        return IsSafe(root, combined);
    }

    private static void CreateLink(string root, string path, string target, IReadOnlyDictionary<string, string> links)
    {
        var linkTarget = OperatingSystem.IsWindows() ? target.Replace('/', '\\') : target;
        try
        {
            File.CreateSymbolicLink(path, linkTarget);
        }
        catch (Exception ex) when (OperatingSystem.IsWindows()
            && ex is UnauthorizedAccessException or IOException { HResult: unchecked((int)0x80070522) })
        {
            CopyLinkTarget(root, path, target, links);
        }
    }

    internal static void CopyLinkTarget(string root, string path, string target, IReadOnlyDictionary<string, string> links)
    {
        var current = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, target));
        for (var hops = 0; hops < 16; hops++)
        {
            var rel = Path.GetRelativePath(root, current).Replace('\\', '/');
            if (!IsSafe(root, rel)) throw new InvalidDataException($"Archive link target '{target}' leaves the folder.");
            if (!links.TryGetValue(rel, out var next)) break;
            if (!IsSafeLink(root, Path.GetDirectoryName(current)!, next))
                throw new InvalidDataException($"Archive link target '{next}' leaves the folder.");
            current = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(current)!, next));
        }
        if (!File.Exists(current))
            throw new InvalidDataException($"Archive link '{Path.GetRelativePath(root, path)}' cannot be created without symlink permission.");
        File.Copy(current, path, overwrite: true);
    }

    private static async Task WriteAsync(string root, string name, Stream data, int mode, CancellationToken ct)
    {
        var path = Destination(root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Delete(path); // a link left here by an earlier archive goes, not the file behind it
        await using (var output = new FileStream(path, FileMode.CreateNew))
            await data.CopyToAsync(output, ct).ConfigureAwait(false);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead
                | (UnixFileMode)(mode & 0x49)); // only the execute bits, never setuid
    }

    private static string Destination(string root, string name)
    {
        if (!IsSafe(root, name)) throw new InvalidDataException($"Archive entry '{name}' leaves the folder.");
        var path = Path.GetFullPath(Path.Combine(root, name));
        for (var dir = Path.GetDirectoryName(path)!; dir.Length > root.Length; dir = Path.GetDirectoryName(dir)!)
            if (new DirectoryInfo(dir).LinkTarget != null)
                throw new InvalidDataException($"Archive entry '{name}' goes through a link.");
        return path;
    }

    private static bool IsSafe(string root, string name) => !name.Contains('\\') && RainAssetInstaller.IsInside(root, name);
}
