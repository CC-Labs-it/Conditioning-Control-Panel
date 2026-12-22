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

namespace ConditioningControlPanel.Services.LocalLlm;

/// <summary>llama.cpp's own server from a pinned release. For a new release, edit <c>llamacpp-packages.json</c> next to this
/// file, with the digests from the GitHub release's asset data.</summary>
/// <param name="root">CCP's engines folder. Each release and variant gets its own folder in it.</param>
public sealed class LlamaCppEngine(HttpClient http, string root) : ILocalEngine
{
    /// <summary>The packages for one system and card. Paths are relative to <paramref name="Folder"/>.</summary>
    internal sealed record Variant(string Folder, HostOs Os, GpuVendor Gpu, string Server, IReadOnlyList<string> LibraryFolders,
        long UnpackedBytes, IReadOnlyList<DownloadFile> Packages);

    private static readonly Lazy<IReadOnlyList<Variant>> Shipped = new(() =>
    {
        using var stream = typeof(LlamaCppEngine).Assembly.GetManifestResourceStream("llamacpp-packages.json")!;
        return JsonSerializer.Deserialize<List<Variant>>(stream, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter() },
        })!;
    });

    internal IReadOnlyList<Variant> Variants { get; init; } = Shipped.Value;
    internal Func<string, long?> Free { get; init; } = FileSetDownloader.FreeBytes;
    internal Func<string, string?> GetEnv { get; init; } = Environment.GetEnvironmentVariable;

    public LocalEngineKind Kind => LocalEngineKind.LlamaCpp;

    public IReadOnlyList<DownloadFile>? PackagesFor(HardwareReport pc) => Find(pc)?.Packages;

    public bool IsInstalled(HardwareReport pc) => Find(pc) is { } variant && File.Exists(ServerPath(variant));

    public async Task InstallAsync(HardwareReport pc, IProgress<DownloadProgress>? progress = null, CancellationToken ct = default)
    {
        var variant = Require(pc);
        if (File.Exists(ServerPath(variant))) return;
        var target = Path.Combine(root, variant.Folder);
        string downloads = target + ".download", unpacking = target + ".unpacking";
        DeleteFolder(unpacking);

        var needed = FileSetDownloader.NeededBytes(variant.Packages, downloads) + variant.UnpackedBytes;
        if (Free(root) is long free && free < needed)
            throw new DownloadException(DownloadFailure.DiskFull, $"{needed} bytes needed, {free} free");
        await new FileSetDownloader(http) { Free = Free }.DownloadAsync(variant.Packages, downloads, progress, ct).ConfigureAwait(false);

        try
        {
            foreach (var package in variant.Packages)
                await ArchiveExtractor.ExtractAsync(Path.Combine(downloads, package.Path), unpacking, ct).ConfigureAwait(false);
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

    public LocalEngineStart Describe(HardwareReport pc, LocalModelBuild build, string modelFolder, int context, int port, int reserveMib)
    {
        var variant = Require(pc);
        var folder = Path.Combine(root, variant.Folder);
        var model = Path.Combine(modelFolder, build.Files.First(f => f.Path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)).Path);
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var address = $"http://127.0.0.1:{port}";

        var environment = new Dictionary<string, string> { ["LLAMA_API_KEY"] = key };
        if (variant.Gpu == GpuVendor.Nvidia && pc.Gpus[0].Index is int gpuIndex)
        {
            environment["CUDA_DEVICE_ORDER"] = "PCI_BUS_ID";
            environment["CUDA_VISIBLE_DEVICES"] = gpuIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        if (variant.LibraryFolders.Count > 0)
        {
            var ours = string.Join(':', variant.LibraryFolders.Select(f => Path.Combine(folder, f)));
            var existing = GetEnv("LD_LIBRARY_PATH");
            environment["LD_LIBRARY_PATH"] = string.IsNullOrEmpty(existing) ? ours : $"{ours}:{existing}";
        }
        // Omit -ngl 999: in llama.cpp b13584 an explicit -ngl disables --fit-target VRAM reservation.
        // --sleep-idle-seconds 600 frees VRAM after 10 minutes idle while /health still returns 200 without waking it.
        var arguments = new List<string>
        {
            "-m", model, "-c", $"{context}", "-fa", "on", "-np", "1",
            "--host", "127.0.0.1", "--port", $"{port}", "--jinja", "--no-webui", "--sleep-idle-seconds", "600",
            "--fit-target", Math.Max(0, reserveMib).ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        // /health answers without the key.
        return new(new EngineLaunch(ServerPath(variant), arguments, environment, folder, new Uri(address + "/health")),
            new LocalEndpoint(new Uri(address + "/v1"), key, build.Id, context));
    }

    // The strongest card decides. NVIDIA never gets Vulkan: it hung in 1 of 8 test runs.
    private Variant? Find(HardwareReport pc) =>
        pc.Gpus.Count == 0 ? null : Variants.FirstOrDefault(v => v.Os == pc.Os && v.Gpu == pc.Gpus[0].Vendor);

    private Variant Require(HardwareReport pc) =>
        Find(pc) ?? throw new InvalidOperationException("llama.cpp has no package for this PC.");

    private string ServerPath(Variant variant) => Path.Combine(root, variant.Folder, variant.Server);

    private static void DeleteFolder(string folder)
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }
}
