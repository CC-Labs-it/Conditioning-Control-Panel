using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;

namespace ConditioningControlPanel.Services.LocalLlm;

/// <summary>Basalt for the RTX 50 series, in a Python of its own. <c>basalt-packages.json</c> next to this file pins every part
/// with its licence; for a new release, take the wheels' versions from its <c>uv.lock</c>. Windows needs no Visual C++
/// install: the programs link it in, and Python and numpy bring their own copy.</summary>
/// <param name="root">CCP's engines folder. Each release and variant gets its own folder in it.</param>
public sealed class BasaltEngine(HttpClient http, string root) : PinnedEngine(http, root, "basalt-packages.json")
{
    private const string Release = "basalt-v0.10.0";
    private static readonly Version MinGlibc = new(2, 38), MinLinuxDriver = new(580, 95, 5), FixedDriver615 = new(615, 71, 9);

    public override LocalEngineKind Kind => LocalEngineKind.Basalt;

    // The limits here and below: https://github.com/jesdga95/basalt/blob/v0.10.0/docs/platforms.md
    private protected override int MinDriver(uint? card) => 580;

    // Only compute capability 12.0. By https://pci-ids.ucw.cz/v2.2/pci.ids, the data center chips (10.x) and Jetson come before
    // 2B80, and 2Exx is the DGX and RTX Spark (12.1).
    private protected override bool IsFor(GpuInfo card) =>
        card.IsBlackwell && card.DeviceId is null or (>= 0x2b80 and <= 0x2dff) or >= 0x2f00;

    public override CudaProblem? CudaProblem(HardwareReport pc) =>
        pc.Gpus.FirstOrDefault() is not { } gpu || !IsFor(gpu) ? null
        : base.CudaProblem(pc) is { } problem ? problem
        : pc.Os == HostOs.Linux && gpu.DriverVersion is { } version && version < MinLinuxDriver ? new(CudaProblemKind.DriverTooOld, 580, "580.95.05")
        // Every reply loops without end on these.
        : pc.Os == HostOs.Linux && gpu.DriverVersion is { Major: 615 } driver && driver < FixedDriver615 ? new(CudaProblemKind.DriverTooOld, 615, "615.71.09")
        : pc.Glibc is { } glibc && glibc < MinGlibc ? new(CudaProblemKind.SystemTooOld)
        : null;

    /// <summary>Also writes the key file, which keeps the key out of the process list.</summary>
    public override LocalEngineStart Describe(HardwareReport pc, LocalModelBuild build, string modelFolder, int context, int port, int reserveMib = 0, LocalOffload? offload = null)
    {
        var variant = Starting(pc);
        var windows = variant.Os == HostOs.Windows;
        string folder = FolderOf(variant), home = Path.Combine(folder, "home"), keyFile = Path.Combine(folder, "api-key");
        var release = Path.Combine(folder, $"{Release}-{(windows ? "windows" : "linux")}-x64");
        var model = Path.Combine(modelFolder, build.Files.First(f => f.Path.EndsWith(".basalt", StringComparison.OrdinalIgnoreCase)).Path);
        var key = NewKey();
        Directory.CreateDirectory(home);
        WritePrivate(keyFile, key);

        var sep = windows ? ';' : ':';
        var libVar = windows ? "PATH" : "LD_LIBRARY_PATH";
        var libraries = string.Join(sep, variant.LibraryFolders.Select(f => Path.Combine(folder, f)));
        var existingLibs = GetEnv(libVar);
        var environment = new Dictionary<string, string>
        {
            [libVar] = string.IsNullOrEmpty(existingLibs) ? libraries : libraries + sep + existingLibs,
            // Its log goes to .cache/basalt in the home folder, and no option moves it.
            [windows ? "USERPROFILE" : "HOME"] = home,
            ["CUDA_CACHE_PATH"] = Path.Combine(home, "cuda"),
        };
        if (pc.Gpus.Count > 0 && pc.Gpus[0].Index is int gpuIndex)
        {
            environment["CUDA_DEVICE_ORDER"] = "PCI_BUS_ID";
            environment["CUDA_VISIBLE_DEVICES"] = gpuIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        // -E and -s: nothing from the user's own Python. The catalog's VRAM figures assume --kv int8.
        // Without --health-loading 503, /health already says 200 while the model loads. It answers without the key.
        var arguments = new List<string>
        {
            "-E", "-s", "-u", "-X", "utf8", "-m", "serve.server",
            "--engine-bin", Path.Combine(release, "bin", windows ? "basalt.exe" : "basalt"), "--model", model, "--alias", build.Id,
            "--host", "127.0.0.1", "--port", $"{port}", "--api-key-file", keyFile, "--health-loading", "503",
            "--max-context", $"{context}", "--kv", "int8",
            "--temperature", "0.8", "--top-k", "40", "--top-p", "0.95", "--min-p", "0.05",
        };
        if (reserveMib > 0)
        {
            arguments.Add("--vram-reserve-mib");
            arguments.Add(reserveMib.ToString(CultureInfo.InvariantCulture));
        }
        if (offload != null)
        {
            arguments.Add("--expert-cache");
            arguments.Add("auto");
            // Leave two physical cores for video and desktop; cap at 8 where host memory bandwidth saturates.
            arguments.Add("--pool-workers");
            arguments.Add(Math.Clamp(pc.PhysicalCores - 2, 1, 8).ToString(CultureInfo.InvariantCulture));
        }
        var address = $"http://127.0.0.1:{port}";
        return new(new EngineLaunch(ServerPath(variant), arguments, environment, release, new Uri(address + "/health")),
            new LocalEndpoint(new Uri(address + "/v1"), key, build.Id, context));
    }
}
