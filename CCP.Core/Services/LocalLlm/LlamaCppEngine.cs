using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;

namespace ConditioningControlPanel.Services.LocalLlm;

/// <summary>llama.cpp's own server from a pinned release. For a new release, edit <c>llamacpp-packages.json</c> next to this
/// file, with the digests from the GitHub release's asset data. NVIDIA gets Vulkan only when CUDA cannot run:
/// it hung in 1 of 8 test runs.</summary>
/// <param name="root">CCP's engines folder. Each release and variant gets its own folder in it.</param>
public sealed class LlamaCppEngine(HttpClient http, string root) : PinnedEngine(http, root, "llamacpp-packages.json")
{
    public override LocalEngineKind Kind => LocalEngineKind.LlamaCpp;

    // 580 on Linux and Windows for every CUDA 13.x program: https://docs.nvidia.com/cuda/cuda-toolkit-release-notes/, table 3.
    // Turing or newer, and only sm_86, 89, 103, 120 and 121 as finished kernels: for CUDA 13 the rest is PTX ("-virtual") in
    // https://github.com/ggml-org/llama.cpp/blob/b13584/ggml/src/ggml-cuda/CMakeLists.txt. The driver compiles PTX, and the 9.5
    // of CUDA 13.5 takes an R620 driver: https://docs.nvidia.com/cuda/parallel-thread-execution/, release notes. Those cards are
    // Turing and A100 (1E00 to 21FF), Hopper (23xx) and the first Blackwell for data centers (2900 to 2AFF).
    private protected override int MinDriver(uint? card) =>
        card is < 0x2200 or (>= 0x2300 and <= 0x23ff) or (>= 0x2900 and <= 0x2aff) ? 620 : 580;

    public override LocalEngineStart Describe(HardwareReport pc, LocalModelBuild build, string modelFolder, int context, int port, int reserveMib = 0, LocalOffload? offload = null)
    {
        var variant = Starting(pc);
        var folder = FolderOf(variant);
        var model = Path.Combine(modelFolder, build.Files.First(f => f.Path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)).Path);
        var key = NewKey();
        var address = $"http://127.0.0.1:{port}";

        var environment = new Dictionary<string, string> { ["LLAMA_API_KEY"] = key };
        if (variant.Gpu == GpuVendor.Nvidia && !variant.Vulkan && pc.Gpus[0].Index is int gpuIndex)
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
}
