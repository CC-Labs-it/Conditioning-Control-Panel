using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace ConditioningControlPanel.Services.LocalLlm;

/// <summary>An engine made of pinned packages, listed per system and card in an embedded JSON file.</summary>
/// <param name="root">CCP's engines folder. Each release and variant gets its own folder in it.</param>
/// <param name="resource">The embedded package list.</param>
public abstract class PinnedEngine(HttpClient http, string root, string resource) : ILocalEngine
{
    /// <summary>Per-GPU-architecture delta packages (for example AMD ROCm gfx targets).</summary>
    internal sealed record Target(long UnpackedBytes, IReadOnlyList<DownloadFile> Packages);

    /// <summary>The packages for one system and card. Paths are relative to <paramref name="Folder"/>.</summary>
    /// <param name="WheelFolder">Where Python wheels are unpacked: Python's own site-packages.</param>
    /// <param name="Vulkan">Needs no CUDA, so an NVIDIA card that cannot run CUDA gets it too.</param>
    internal sealed record Variant(string Folder, HostOs Os, GpuVendor Gpu, string Server, IReadOnlyList<string> LibraryFolders,
        long UnpackedBytes, IReadOnlyList<DownloadFile> Packages, string WheelFolder = "", bool Vulkan = false,
        IReadOnlyDictionary<string, Target>? Targets = null);

    private IReadOnlyList<Variant>? _variants;
    private volatile string? _started;   // the folder of the last start: it may be running
    internal IReadOnlyList<Variant> Variants { get => _variants ??= Load(resource); init => _variants = value; }
    internal Action<string> Flush { get; init; } = FlushFile;

    public abstract LocalEngineKind Kind { get; }

    public abstract LocalEngineStart Describe(HardwareReport pc, LocalModelBuild build, string modelFolder, int context, int port, int reserveMib = 0, LocalOffload? offload = null);

    public IReadOnlyList<DownloadFile>? PackagesFor(HardwareReport pc) => Find(pc)?.Packages;

    /// <summary>The oldest driver branch that runs this engine's CUDA package on a card, given its PCI device id.</summary>
    private protected abstract int MinDriver(uint? card);

    /// <summary>False: this engine is not made for the card, so there is no package and nothing to explain.</summary>
    private protected virtual bool IsFor(GpuInfo card) => true;

    // Both pins are CUDA 13 builds with no kernels for a card before Turing (sm_75). Turing starts at PCI id 1E00 and Volta ends
    // at 1DFF: https://pci-ids.ucw.cz/v2.2/pci.ids. Each engine names the source of its own limits.
    public virtual CudaProblem? CudaProblem(HardwareReport pc) =>
        pc.Gpus.FirstOrDefault() is not { Vendor: GpuVendor.Nvidia } gpu ? null
        : gpu.DeviceId < 0x1e00 ? new(CudaProblemKind.CardTooOld)
        : gpu.DriverMajor < MinDriver(gpu.DeviceId) ? new(CudaProblemKind.DriverTooOld, MinDriver(gpu.DeviceId))
        : null;   // an unknown card or driver is not an old one

    public long UnpackedBytes(HardwareReport pc) => Find(pc)?.UnpackedBytes ?? 0;

    public long LeftToDownload(HardwareReport pc) => Find(pc) is { } variant && !File.Exists(ServerPath(variant))
        ? FileSetDownloader.NeededBytes(variant.Packages, DownloadsOf(variant)) : 0;

    public bool IsInstalled(HardwareReport pc) => Find(pc) is { } variant && File.Exists(ServerPath(variant));

    public async Task InstallAsync(HardwareReport pc, IProgress<DownloadProgress>? progress = null, CancellationToken ct = default)
    {
        var variant = Require(pc);
        var target = FolderOf(variant);
        if (File.Exists(ServerPath(variant))) { RemoveOthers(target); return; }
        string downloads = DownloadsOf(variant), unpacking = target + ILocalEngine.UnpackingSuffix;
        DeleteFolder(unpacking);

        await new FileSetDownloader(http).DownloadAsync(variant.Packages, downloads, progress, ct).ConfigureAwait(false);

        // The bytes are all here, so the bar would stand still without a word.
        var size = variant.Packages.Sum(p => p.Size);
        progress?.Report(new(size, size, Unpacking: true));
        try
        {
            var wheels = Path.Combine(unpacking, variant.WheelFolder);
            foreach (var package in variant.Packages)
                await ArchiveExtractor.ExtractAsync(Path.Combine(downloads, package.Path),
                    package.Path.EndsWith(".whl", StringComparison.Ordinal) ? wheels : unpacking, ct).ConfigureAwait(false);
            PlaceWheelData(wheels);
            PlaceSdistPackages(unpacking, wheels);
            if (!File.Exists(Path.Combine(unpacking, variant.Server)))
                throw new InvalidDataException($"The packages hold no {variant.Server}.");
            // Before the move: after a power cut an empty file would count as installed. In parallel: 10,000 small
            // files took 6 to 15 s one by one and 1 s this way, and exllamav3 has more.
            await Parallel.ForEachAsync(Directory.EnumerateFiles(unpacking, "*", new EnumerationOptions
                { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }), ct, (file, _) =>
            {
                Flush(file);
                return ValueTask.CompletedTask;
            }).ConfigureAwait(false);
            DeleteFolder(target);   // an install that lost its server file
            Directory.Move(unpacking, target);
        }
        catch (Exception ex)
        {
            TryDelete(unpacking);
            if (ex is InvalidDataException) TryDelete(downloads);   // damaged on disk after its check: the downloader would keep it for its size
            throw;
        }
        TryDelete(downloads);
        RemoveOthers(target);
    }

    /// <summary>Removes this engine's other releases and variants, but not the one that may be running: a later install does that.</summary>
    private void RemoveOthers(string target)
    {
        foreach (var folder in Directory.GetDirectories(root, Family(Path.GetFileName(target))))
            if (folder != target && folder != _started) TryDelete(folder);
    }

    /// <summary>What pip does for a wheel that keeps modules in name.data/purelib or platlib: they belong in site-packages.</summary>
    private static void PlaceWheelData(string wheels)
    {
        foreach (var data in Directory.GetDirectories(wheels, "*.data"))
            foreach (var kind in new[] { "purelib", "platlib" }.Select(k => Path.Combine(data, k)).Where(Directory.Exists))
                foreach (var file in Directory.GetFiles(kind, "*", SearchOption.AllDirectories))
                {
                    var place = Path.Combine(wheels, Path.GetRelativePath(kind, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(place)!);
                    File.Move(file, place, overwrite: true);
                }
    }

    /// <summary>Moves pre-built src-layout Python sdists (such as AMD's rocm_sdk) into site-packages.</summary>
    private static void PlaceSdistPackages(string unpacking, string wheels)
    {
        if (string.Equals(unpacking, wheels, StringComparison.Ordinal) || !Directory.Exists(wheels)) return;
        foreach (var dir in Directory.GetDirectories(unpacking))
        {
            var src = Path.Combine(dir, "src");
            if (!Directory.Exists(src) || Directory.GetDirectories(src, "*.egg-info").Length == 0) continue;
            foreach (var entry in Directory.GetFileSystemEntries(src))
            {
                var place = Path.Combine(wheels, Path.GetFileName(entry));
                if (Directory.Exists(entry))
                {
                    DeleteFolder(place);
                    Directory.Move(entry, place);
                }
                else File.Move(entry, place, overwrite: true);
            }
        }
    }

    // The strongest card decides.
    private Variant? Find(HardwareReport pc)
    {
        if (pc.Gpus.Count == 0 || !IsFor(pc.Gpus[0])) return null;
        var variant = Variants.FirstOrDefault(v => v.Os == pc.Os
            && (CudaProblem(pc) == null ? v.Gpu == pc.Gpus[0].Vendor : v.Vulkan));
        if (variant?.Targets == null) return variant;
        var gfx = pc.Gpus[0].GfxTarget;
        if (string.IsNullOrEmpty(gfx) || !variant.Targets.TryGetValue(gfx, out var target)) return null;
        return variant with
        {
            Folder = $"{variant.Folder}-{gfx}",
            UnpackedBytes = variant.UnpackedBytes + target.UnpackedBytes,
            Packages = [.. variant.Packages, .. target.Packages],
            Targets = null,
        };
    }

    private Variant Require(HardwareReport pc) =>
        Find(pc) ?? throw new InvalidOperationException($"{Kind} has no package for this PC.");

    /// <summary>The variant to start now.</summary>
    private protected Variant Starting(HardwareReport pc)
    {
        var variant = Require(pc);
        _started = FolderOf(variant);
        return variant;
    }

    private protected static string NewKey() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    /// <summary>Readable by this user only. On Windows the user's own data folder sees to that.</summary>
    private protected static void WritePrivate(string path, string text, UnixFileMode extra = UnixFileMode.None)
    {
        File.Delete(path);   // the mode counts only for a new file
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | extra;
        using var writer = new StreamWriter(path, options);
        writer.Write(text);
    }

    private protected string FolderOf(Variant variant) => Path.Combine(root, variant.Folder);

    private string DownloadsOf(Variant variant) => FolderOf(variant) + ".download";

    private protected string ServerPath(Variant variant) => Path.Combine(FolderOf(variant), variant.Server);

    private static IReadOnlyList<Variant> Load(string resource)
    {
        using var stream = typeof(PinnedEngine).Assembly.GetManifestResourceStream(resource)!;
        return JsonSerializer.Deserialize<List<Variant>>(stream, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter() },
        })!;
    }

    // By name: the race game keeps its own engine in the same root.
    public IReadOnlyList<string> Folders => Directory.Exists(root) ? Directory.GetDirectories(root, Family(Variants[0].Folder)) : [];

    private static string Family(string folder) => folder.Split('-')[0] + "-*";

    private static void DeleteFolder(string folder)
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    internal Func<string, string?> GetEnv { get; init; } = Environment.GetEnvironmentVariable;

    internal static void FlushFile(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            // Linux fsync succeeds on a read-only descriptor and avoids unnecessary write locks.
            using var ro = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            ro.Flush(flushToDisk: true);
            return;
        }
        // Windows needs write access to flush, which can briefly collide with real-time AV scans on newly unpacked DLLs.
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var rw = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                rw.Flush(flushToDisk: true);
                return;
            }
            catch (IOException) when (attempt < 5) { Thread.Sleep(50 * (attempt + 1)); }
        }
    }

    /// <summary>For cleaning up: a file that is in use must not turn a good install into a failed one, or hide the real error.</summary>
    private static void TryDelete(string folder)
    {
        try { DeleteFolder(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning("Local AI: {Folder} could not be removed: {Error}", folder, ex.Message);
        }
    }
}
