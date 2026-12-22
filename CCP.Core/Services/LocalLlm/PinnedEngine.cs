using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace ConditioningControlPanel.Services.LocalLlm;

/// <summary>An engine made of pinned packages, listed per system and card in an embedded JSON file.</summary>
/// <param name="root">CCP's engines folder. Each release and variant gets its own folder in it.</param>
/// <param name="resource">The embedded package list.</param>
public abstract class PinnedEngine(HttpClient http, string root, string resource) : ILocalEngine
{
    /// <summary>The packages for one system and card. Paths are relative to <paramref name="Folder"/>.</summary>
    /// <param name="WheelFolder">Where Python wheels are unpacked: Python's own site-packages.</param>
    internal sealed record Variant(string Folder, HostOs Os, GpuVendor Gpu, string Server, IReadOnlyList<string> LibraryFolders,
        long UnpackedBytes, IReadOnlyList<DownloadFile> Packages, string WheelFolder = "");

    private IReadOnlyList<Variant>? _variants;
    internal IReadOnlyList<Variant> Variants { get => _variants ??= Load(resource); init => _variants = value; }
    internal Func<string, long?> Free { get; init; } = FileSetDownloader.FreeBytes;

    public abstract LocalEngineKind Kind { get; }

    public abstract LocalEngineStart Describe(HardwareReport pc, LocalModelBuild build, string modelFolder, int context, int port, int reserveMib);

    public IReadOnlyList<DownloadFile>? PackagesFor(HardwareReport pc) => Find(pc)?.Packages;

    public long UnpackedBytes(HardwareReport pc) => Find(pc)?.UnpackedBytes ?? 0;

    public bool IsInstalled(HardwareReport pc) => Find(pc) is { } variant && File.Exists(ServerPath(variant));

    public async Task InstallAsync(HardwareReport pc, IProgress<DownloadProgress>? progress = null, CancellationToken ct = default)
    {
        var variant = Require(pc);
        if (File.Exists(ServerPath(variant))) return;
        var target = FolderOf(variant);
        string downloads = target + ".download", unpacking = target + ".unpacking";
        DeleteFolder(unpacking);

        var needed = FileSetDownloader.NeededBytes(variant.Packages, downloads) + variant.UnpackedBytes;
        if (Free(root) is long free && free < needed)
            throw new DownloadException(DownloadFailure.DiskFull, $"{needed} bytes needed, {free} free");
        await new FileSetDownloader(http) { Free = Free }.DownloadAsync(variant.Packages, downloads, progress, ct).ConfigureAwait(false);

        try
        {
            var wheels = Path.Combine(unpacking, variant.WheelFolder);
            foreach (var package in variant.Packages)
                await ArchiveExtractor.ExtractAsync(Path.Combine(downloads, package.Path),
                    package.Path.EndsWith(".whl", StringComparison.Ordinal) ? wheels : unpacking, ct).ConfigureAwait(false);
            PlaceWheelData(wheels);
            if (!File.Exists(Path.Combine(unpacking, variant.Server)))
                throw new InvalidDataException($"The packages hold no {variant.Server}.");
        }
        catch (InvalidDataException)
        {
            DeleteFolder(downloads);   // damaged on disk after its check: the downloader would keep it for its size
            throw;
        }
        DeleteFolder(target);   // an install that lost its server file
        Directory.Move(unpacking, target);
        DeleteFolder(downloads);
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

    // The strongest card decides.
    private Variant? Find(HardwareReport pc) =>
        pc.Gpus.Count == 0 ? null : Variants.FirstOrDefault(v => v.Os == pc.Os && v.Gpu == pc.Gpus[0].Vendor);

    private protected Variant Require(HardwareReport pc) =>
        Find(pc) ?? throw new InvalidOperationException($"{Kind} has no package for this PC.");

    private protected string FolderOf(Variant variant) => Path.Combine(root, variant.Folder);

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

    private static void DeleteFolder(string folder)
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    internal Func<string, string?> GetEnv { get; init; } = Environment.GetEnvironmentVariable;
}
