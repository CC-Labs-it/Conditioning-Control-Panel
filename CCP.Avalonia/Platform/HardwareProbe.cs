using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.LocalLlm;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>The hardware report for local AI: nvidia-smi for NVIDIA, sysfs (Linux) or DXGI (Windows) for the rest.</summary>
internal sealed class HardwareProbe : IHardwareProbe
{
    private const long Mib = 1024 * 1024;

    // Long enough for a sleeping laptop GPU to wake up.
    private static readonly TimeSpan SmiDeadline = TimeSpan.FromSeconds(5);

    public Task<HardwareReport> ReadAsync() => Task.Run(async () =>
    {
        IReadOnlyList<GpuInfo> cards = Array.Empty<GpuInfo>();
        try
        {
            if (OperatingSystem.IsWindows()) cards = FromDxgi(DxgiAdapters.List());
            else if (OperatingSystem.IsLinux())
                cards = FromSysfs(
                    () => Directory.EnumerateDirectories("/sys/class/drm").Select(Path.GetFileName).OfType<string>(),
                    (card, file) => ReadText($"/sys/class/drm/{card}/device/{file}"),
                    ReadText("/usr/share/libdrm/amdgpu.ids"));
        }
        catch (Exception ex) { Log.Warning(ex, "Local AI: graphics card list unavailable"); }

        var smi = SmiPaths().FirstOrDefault(File.Exists);
        var nvidia = NvidiaSmi.Parse(smi == null ? null : await RunAsync(smi, NvidiaSmi.Arguments, SmiDeadline));
        var (totalRam, availableRam) = OperatingSystem.IsLinux()
            ? RamMib(ReadText("/proc/meminfo"))
            : StallFacts.ReadMemory() is { } mem
                ? (KnownMib((long)Math.Min(mem.PhysTotalBytes, long.MaxValue)), KnownMib((long)Math.Min(mem.PhysAvailBytes, long.MaxValue)))
                : (null, null);
        return new HardwareReport(
            OperatingSystem.IsWindows() ? HostOs.Windows : OperatingSystem.IsLinux() ? HostOs.Linux : HostOs.Unknown,
            Merge(cards, nvidia),
            totalRam, availableRam)
        {
            Glibc = OperatingSystem.IsLinux() ? GlibcVersion() : null,
            HasAvx2AndFma = Avx2.IsSupported && Fma.IsSupported,
            // Two threads per core is the usual case when the system does not say.
            PhysicalCores = (OperatingSystem.IsWindows() ? WindowsCores() : LinuxCores(ReadText("/proc/cpuinfo"))) ?? Math.Max(1, Environment.ProcessorCount / 2),
        };
    });

    private static Version? GlibcVersion()
    {
        try { return Version.TryParse(Marshal.PtrToStringUTF8(gnu_get_libc_version()), out var version) ? version : null; }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException) { return null; }   // another C library
    }

    [DllImport("libc.so.6")]
    private static extern IntPtr gnu_get_libc_version();

    /// <summary>Counts the different pairs of socket and core.</summary>
    internal static int? LinuxCores(string? cpuInfo)
    {
        var (socket, cores) = ("", new HashSet<string>());
        foreach (var line in (cpuInfo ?? "").Split('\n'))
        {
            if (line.StartsWith("physical id")) socket = line;
            else if (line.StartsWith("core id")) cores.Add(socket + line);
        }
        return cores.Count > 0 ? cores.Count : null;
    }

    private static int? WindowsCores()
    {
        try
        {
            uint bytes = 0;
            GetLogicalProcessorInformation(null, ref bytes);   // says how much room it needs
            var entries = new ProcessorEntry[bytes / Marshal.SizeOf<ProcessorEntry>()];
            return GetLogicalProcessorInformation(entries, ref bytes) && entries.Count(e => e.Relationship == 0) is > 0 and var cores ? cores : null;
        }
        catch (Exception ex) { Log.Warning(ex, "Local AI: processor cores unavailable"); return null; }
    }

    /// <summary>SYSTEM_LOGICAL_PROCESSOR_INFORMATION. Relationship 0 is one physical core.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessorEntry { public nuint Mask; public int Relationship; public ulong Detail1, Detail2; }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLogicalProcessorInformation([Out] ProcessorEntry[]? buffer, ref uint bytes);

    internal static (long? Total, long? Available) RamMib(string? memInfo)
    {
        var (totalKb, availableKb) = RenderBudget.ParseMemInfo(memInfo);
        return (KnownMib(totalKb * 1024), KnownMib(availableKb * 1024));
    }

    /// <summary>nvidia-smi knows more about NVIDIA cards; when it said nothing, the system's own entry stays.</summary>
    internal static IReadOnlyList<GpuInfo> Merge(IReadOnlyList<GpuInfo> cards, IReadOnlyList<GpuInfo> nvidia) =>
        HardwareReport.StrongestFirst(nvidia.Concat(cards.Where(c => nvidia.Count == 0 || c.Vendor != GpuVendor.Nvidia)));

    internal static IReadOnlyList<GpuInfo> FromDxgi(IEnumerable<RenderBudget.DxgiAdapter> adapters) =>
        adapters.Where(a => !a.IsSoftware)
            .Select(a => (Id: new RenderBudget.LinuxGpuDevice("", a.VendorId, a.DeviceId), Adapter: a))
            .Where(x => !x.Id.IsVirtual)
            .Select(x => Card(x.Id, x.Adapter.Name, (long)(x.Adapter.DedicatedBytes / Mib), null))
            .ToList();

    internal static IReadOnlyList<GpuInfo> FromSysfs(
        Func<IEnumerable<string>> listCards, Func<string, string, string?> read, string? amdNames) =>
        RenderBudget.ReadLinuxGpus(listCards, read).Where(g => !g.IsVirtual).Select(g =>
        {
            // Only amdgpu publishes these two files; other drivers leave both sizes unknown.
            var total = Bytes(read(g.CardName, "mem_info_vram_total"));
            var used = Bytes(read(g.CardName, "mem_info_vram_used"));
            var name = g.VendorId == 0x1002
                ? AmdName(amdNames, g.DeviceId, RenderBudget.ParseHexId(read(g.CardName, "revision"))) : null;
            return Card(g, name, total / Mib, total is { } t && used is { } u ? Math.Max(0, t - u) / Mib : null);
        }).ToList();

    private static GpuInfo Card(RenderBudget.LinuxGpuDevice gpu, string? name, long? totalMib, long? freeMib)
    {
        var vendor = gpu.VendorId switch
        {
            0x10de => GpuVendor.Nvidia, 0x1002 => GpuVendor.Amd, 0x8086 => GpuVendor.Intel, _ => GpuVendor.Unknown,
        };
        return new GpuInfo(vendor,
            string.IsNullOrWhiteSpace(name) ? $"{vendor} GPU 0x{gpu.DeviceId:x4}" : name.Trim(),
            totalMib, freeMib,
            vendor == GpuVendor.Nvidia && NvidiaSmi.IsBlackwell(gpu.DeviceId),
            vendor switch
            {
                GpuVendor.Amd => !GlassroadHostRules.IsDiscreteGpu(gpu) || IsOtherAmdApu(gpu.DeviceId),
                GpuVendor.Intel => !GlassroadHostRules.IsDiscreteGpu(gpu) && !IsOtherIntelCard(gpu.DeviceId),
                _ => !GlassroadHostRules.IsDiscreteGpu(gpu),
            }) { DeviceId = gpu.DeviceId };
    }

    // Ids missing from GlassroadHostRules; adding them there would change the game's quality tier.
    // The ranges are Kaveri, Llano, and Ontario up to Stoney: pci.ids lists only APUs in them.
    private static bool IsOtherAmdApu(uint deviceId) => deviceId is
        0x15e7 or 0x1506 or 0x1435 or 0x1901 or 0x150e or 0x1586 or 0x1114 or 0x1902 or 0x164d or 0x164f
        or (>= 0x1304 and <= 0x131d) or (>= 0x9640 and <= 0x964f) or (>= 0x9802 and <= 0x99a4);

    // DG1 and Battlemage G31.
    private static bool IsOtherIntelCard(uint deviceId) => deviceId is
        (>= 0x4905 and <= 0x4909) or (>= 0xe220 and <= 0xe223);

    /// <summary>The product name from libdrm's list, lines of "744C,	C8,	AMD Radeon RX 7900 XTX".</summary>
    private static string? AmdName(string? list, uint deviceId, uint? revision)
    {
        foreach (var line in (list ?? "").Split('\n'))
        {
            var f = line.Split(',', 3, StringSplitOptions.TrimEntries);
            if (f.Length == 3 && RenderBudget.ParseHexId(f[0]) == deviceId && RenderBudget.ParseHexId(f[1]) == revision) return f[2];
        }
        return null;
    }

    private static IEnumerable<string> SmiPaths() => OperatingSystem.IsWindows()
        ? new[]
        {
            Path.Combine(WindowsPrograms.SystemDir, "nvidia-smi.exe"),
            // Where drivers before 2019 put it.
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe"),
        }
        // The last two are NixOS and WSL.
        : new[] { "/usr/bin/nvidia-smi", "/run/current-system/sw/bin/nvidia-smi", "/usr/lib/wsl/lib/nvidia-smi" };

    /// <summary>The tool's stdout, or null when it is missing, fails or outlives the deadline.</summary>
    internal static async Task<string?> RunAsync(string path, IEnumerable<string> arguments, TimeSpan deadline)
    {
        try
        {
            var start = new ProcessStartInfo(path)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            using var limit = new CancellationTokenSource(deadline);
            try
            {
                var stdout = process.StandardOutput.ReadToEndAsync(limit.Token);
                // Drained so that a chatty tool cannot block on a full pipe.
                var stderr = process.StandardError.ReadToEndAsync(limit.Token);
                await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(limit.Token)).WaitAsync(limit.Token);
                if (process.ExitCode == 0) return await stdout;
                Log.Information("Local AI: {Tool} exited with {Code}", path, process.ExitCode);
            }
            catch (OperationCanceledException)
            {
                Log.Warning("Local AI: {Tool} gave no answer in {Seconds} s", path, deadline.TotalSeconds);
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) { Log.Warning(ex, "Local AI: {Tool} could not run", path); }
        return null;
    }

    private static string? ReadText(string path)
    {
        try { return File.ReadAllText(path); }
        catch { return null; }
    }

    private static long? Bytes(string? text) => long.TryParse(text?.Trim(), out var bytes) ? bytes : null;

    // The memory readers answer 0 when they fail.
    private static long? KnownMib(long bytes) => bytes > 0 ? bytes / Mib : null;
}
