using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.Companion.Rain;
using Serilog;

namespace ConditioningControlPanel.Services.LocalLlm;

/// <param name="Path">Relative to the target folder, with forward slashes.</param>
/// <param name="Sha256">Pinned hex sha256 verified before the file gets its final name.</param>
public sealed record DownloadFile(string Url, string Path, long Size, string? Sha256 = null)
{
    /// <summary>A page with terms that whoever downloads this file accepts.</summary>
    public string? Terms { get; init; }
}

/// <summary>Bytes over the whole set. Received drops when a file has to restart.</summary>
/// <param name="Unpacking">The download is complete and its files are being unpacked, which takes a while without news.</param>
public readonly record struct DownloadProgress(long Received, long Total, bool Unpacking = false);

/// <summary>
/// Downloads a pinned set of files into a folder. Call it again after a cancel, a failure or an app restart and it
/// continues. A file gets its final name only after its check, so one that is there with the right size is done:
/// give every pinned revision its own folder. Expected failures throw <see cref="DownloadException"/>.
/// </summary>
public sealed class FileSetDownloader(HttpClient http)
{
    private const string Tag = "LocalLlm";

    internal Func<string, long?> Free { get; init; } = FreeBytes;
    internal TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(3);
    internal TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(60);

    public async Task DownloadAsync(IReadOnlyList<DownloadFile> files, string folder,
        IProgress<DownloadProgress>? progress = null, CancellationToken ct = default)
    {
        foreach (var file in files)
        {
            if (file.Path.Contains('\\') || !RainAssetInstaller.IsInside(folder, file.Path))
                throw new DownloadException(DownloadFailure.UnsafePath, $"'{file.Path}' leaves the download folder");
            if (string.IsNullOrWhiteSpace(file.Sha256))
                throw new DownloadException(DownloadFailure.Mismatch, $"'{file.Path}' has no pinned sha256");
        }

        var needed = NeededBytes(files, folder);
        if (Free(folder) is long free && free < needed)
            throw new DownloadException(DownloadFailure.DiskFull, $"{needed} bytes needed, {free} free");

        var total = files.Sum(f => f.Size);
        var todo = files.Where(f => !IsDone(f, folder)).ToList();
        var done = total - todo.Sum(f => f.Size);
        progress?.Report(new(done, total));

        foreach (var file in todo)
        {
            var before = done;
            await DownloadOneAsync(file, folder, received => progress?.Report(new(before + received, total)), ct).ConfigureAwait(false);
            done += file.Size;
        }
    }

    /// <summary>Bytes still to be written for this set.</summary>
    public static long NeededBytes(IEnumerable<DownloadFile> files, string folder)
        => files.Where(f => !IsDone(f, folder)).Sum(f =>
        {
            var partial = new FileInfo(PartialPath(f, folder));
            return f.Size - (partial.Exists ? Math.Min(partial.Length, f.Size) : 0);
        });

    /// <summary>Free bytes where <paramref name="folder"/> is or will be, or null when the system cannot tell.</summary>
    public static long? FreeBytes(string folder) => FreeBytes(folder, Directory.Exists);

    internal static long? FreeBytes(string folder, Func<string, bool> exists)
    {
        try
        {
            var dir = Path.GetFullPath(folder);
            while (!exists(dir)) dir = Path.GetDirectoryName(dir) ?? throw new DirectoryNotFoundException($"{dir} is not there");
            // Unix asks the file system behind the path itself, so mounts and links need no lookup.
            // shortcut: on Windows a volume mounted in a folder reads as its drive letter, use GetDiskFreeSpaceEx in the head if reported.
            if (OperatingSystem.IsWindows())
                dir = Path.GetPathRoot(new DirectoryInfo(dir).ResolveLinkTarget(true)?.FullName ?? dir)!;
            return new DriveInfo(dir).AvailableFreeSpace;
        }
        catch (Exception ex)
        {
            Log.Debug("{Tag}: free space unknown: {Error}", Tag, ex.Message);
            return null;
        }
    }

    private async Task DownloadOneAsync(DownloadFile file, string folder, Action<long> report, CancellationToken ct)
    {
        var target = Path.Combine(folder, file.Path);
        var partial = PartialPath(file, folder);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var download = new ResumableDownload(http, Tag, maxAttempts: 10) { RetryDelay = RetryDelay, StallTimeout = StallTimeout };

        for (var pass = 1; ; pass++)
        {
            await download.PinnedToPartialAsync(file.Path, file.Url, file.Size, file.Sha256, partial,
                (_, received, _) => report(received), ct).ConfigureAwait(false);
            var actual = await ResumableDownload.Sha256Async(partial, ct).ConfigureAwait(false);
            if (string.Equals(actual, file.Sha256, StringComparison.OrdinalIgnoreCase)) break;

            Log.Warning("{Tag}: sha256 of {File} is {Actual}, expected {Expected} (pass {Pass})", Tag, file.Path, actual, file.Sha256, pass);
            File.Delete(partial);
            if (pass == 2) throw new DownloadException(DownloadFailure.Mismatch, $"{file.Path}: wrong sha256 twice");
        }

        File.Move(partial, target, overwrite: true);
        File.Delete(ResumableDownload.NotePath(partial));
    }

    private static string PartialPath(DownloadFile file, string folder) => Path.Combine(folder, file.Path) + ".partial";

    private static bool IsDone(DownloadFile file, string folder)
        => new FileInfo(Path.Combine(folder, file.Path)) is { Exists: true } there && there.Length == file.Size;
}
