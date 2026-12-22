using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;

namespace ConditioningControlPanel.Services.LocalLlm;

/// <summary>exllamav3 behind tabbyAPI, in a Python of its own. NVIDIA (CUDA) on Linux and Windows, and AMD (ROCm, RDNA gfx10
/// to gfx12, untested) on Linux. <c>exllamav3-packages.json</c> next to this file pins every part with its licence; tabbyAPI is
/// AGPL-3.0, so it stays a separate program that is downloaded, never bundled. For a new release, resolve all wheels together
/// (<c>uv pip compile</c>): torch and exllamav3 must match. AMD ROCm 10.0.0 wheel hashes were verified on 2026-12-22 from
/// https://stable.repo.amd.com/rocm/pytorch/whl-next/ and https://stable.repo.amd.com/rocm/core/whl-next/.</summary>
/// <param name="root">CCP's engines folder. Each release and variant gets its own folder in it.</param>
public sealed class ExLlamaV3Engine(HttpClient http, string root) : PinnedEngine(http, root, "exllamav3-packages.json")
{
    private const string TabbyFolder = "tabbyAPI-29d9c46a5b7d7fdc98ba4947ecbc961a7c14c212";

    // Triton compiles C at run time and takes one path as its compiler, without arguments. -w: warnings would fill the output tail.
    private const string CompilerScript = "#!/bin/sh\nexec \"$CCP_ZIG\" cc -w \"$@\"\n";

    public override LocalEngineKind Kind => LocalEngineKind.ExLlamaV3;

    // Turing or newer: https://github.com/turboderp-org/exllamav3/blob/v1.7.5/README.md, "Turing (sm_75) and newer".
    // 580 on Linux and Windows for every CUDA 13.x program: https://docs.nvidia.com/cuda/cuda-toolkit-release-notes/, table 3.
    // Enough for each card, because torch cu130 and exllamav3 cu132 hold finished kernels (not PTX) from sm_75 up: CUDA_ARCH_LIST in
    // https://github.com/pytorch/pytorch/tree/v2.11.0/.ci and cudaarch in exllamav3's .github/workflows/build.yml.
    private protected override int MinDriver(uint? card) => 580;

    /// <summary>Also writes the key file: tabbyAPI reads its keys from the working folder only.</summary>
    public override LocalEngineStart Describe(HardwareReport pc, LocalModelBuild build, string modelFolder, int context, int port, int reserveMib = 0, LocalOffload? offload = null)
    {
        var variant = Starting(pc);
        var folder = FolderOf(variant);
        string tabby = Path.Combine(folder, TabbyFolder), cache = Path.Combine(folder, "cache");
        var key = NewKey();
        WritePrivate(Path.Combine(tabby, "api_tokens.yml"), $"api_key: \"{key}\"\nadmin_key: \"{NewKey()}\"\n");

        // Everything it compiles or tunes stays in the engine's folder, so removing that folder removes it all.
        var environment = new Dictionary<string, string>
        {
            ["TRITON_HOME"] = cache,
            ["TRITON_CACHE_DIR"] = Path.Combine(cache, "triton"),
            [variant.Os == HostOs.Windows ? "LOCALAPPDATA" : "XDG_CACHE_HOME"] = cache,
        };
        if (variant.LibraryFolders.Count > 0)
        {
            var ours = string.Join(':', variant.LibraryFolders.Select(f => Path.Combine(folder, f)));
            var existing = GetEnv("LD_LIBRARY_PATH");
            environment["LD_LIBRARY_PATH"] = string.IsNullOrEmpty(existing) ? ours : $"{ours}:{existing}";
        }
        if (variant.Gpu == GpuVendor.Amd)
        {
            // ROCR_VISIBLE_DEVICES only: setting HIP_VISIBLE_DEVICES alongside it stacks and can hide the chosen card.
            if (pc.Gpus.Count > 0 && pc.Gpus[0].Index is int kfdGpuIndex)
                environment["ROCR_VISIBLE_DEVICES"] = kfdGpuIndex.ToString(CultureInfo.InvariantCulture);
            environment["TRITON_DEFAULT_BACKEND"] = "amd";
            environment["ROCPROFILER_REGISTER_ENABLED"] = "0";
            if (pc.Gpus.Count > 0 && !string.IsNullOrEmpty(pc.Gpus[0].GfxTarget))
                environment["ROCM_SDK_TARGET_FAMILY"] = pc.Gpus[0].GfxTarget;
            environment["MIOPEN_USER_DB_PATH"] = environment["MIOPEN_CUSTOM_CACHE_DIR"] = Path.Combine(cache, "miopen");
        }
        else
        {
            environment["CUDA_CACHE_PATH"] = Path.Combine(cache, "cuda");
            if (pc.Gpus.Count > 0 && pc.Gpus[0].Index is int gpuIndex)
            {
                environment["CUDA_DEVICE_ORDER"] = "PCI_BUS_ID";
                environment["CUDA_VISIBLE_DEVICES"] = gpuIndex.ToString(CultureInfo.InvariantCulture);
            }
        }
        if (variant.Os == HostOs.Linux)   // the Windows Triton brings its own compiler
        {
            var compiler = Path.Combine(tabby, "cc");
            WritePrivate(compiler, CompilerScript, UnixFileMode.UserExecute);
            environment["CC"] = compiler;
            environment["CCP_ZIG"] = Path.Combine(folder, variant.WheelFolder, "ziglang", "zig");
            environment["ZIG_GLOBAL_CACHE_DIR"] = environment["ZIG_LOCAL_CACHE_DIR"] = Path.Combine(cache, "zig");
        }

        var model = new DirectoryInfo(modelFolder);
        // -E and -s: nothing from the user's own Python. The catalog's VRAM figures assume cache mode 8,8. Without the preset,
        // tabbyAPI samples from every token; its values are llama.cpp's defaults.
        var arguments = new List<string>
        {
            "-E", "-s", "-u", "-X", "utf8", Path.Combine(tabby, "main.py"),
            "--host", "127.0.0.1", "--port", $"{port}", "--disable-auth", "false", "--log-auth-keys", "false", "--log-job-text", "false",
            "--model-dir", model.Parent!.FullName, "--model-name", model.Name, "--max-seq-len", $"{context}", "--cache-size", $"{context}",
            "--cache-mode", "8,8", "--max-batch-size", "1", "--override-preset", "safe_defaults",
        };
        if (reserveMib > 0)
        {
            arguments.Add("--autosplit-reserve");
            arguments.Add(reserveMib.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        if (offload != null) arguments.AddRange(OffloadArguments(pc, offload, context));
        var address = $"http://127.0.0.1:{port}";
        // tabbyAPI listens only once the model is loaded (with offload: also warmed up), and /health answers without the key.
        return new(new EngineLaunch(ServerPath(variant), arguments, environment, tabby, new Uri(address + "/health")),
            new LocalEndpoint(new Uri(address + "/v1"), key, build.Id, context));
    }

    private static string[] OffloadArguments(HardwareReport pc, LocalOffload offload, int context) =>
    [
        "--cpu-moe-split-experts", $"{LocalVramPoint.At(offload.Vram, context).CpuExperts}",
        // Leave two cores for video and desktop; cap at 8 where memory bandwidth saturates on big CPUs.
        "--cpu-moe-threads", $"{Math.Clamp(pc.PhysicalCores - 2, 1, 8)}",
        // The experts load minutes longer than the rest. The warmup needs them, and runs before the server listens.
        "--warmup", "true",
        // The catalog's RAM figures assume both: 0.4 GB less for the embedding, and 512 instead of 4096 MB of checkpoints.
        "--embed-stream-from-disk", "true", "--sysmem-recurrent-cache", "512",
    ];
}
