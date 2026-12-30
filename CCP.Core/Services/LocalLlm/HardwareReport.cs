using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace ConditioningControlPanel.Services.LocalLlm;

public enum HostOs { Unknown, Windows, Linux }

public enum GpuVendor { Unknown, Nvidia, Amd, Intel }

/// <summary>One graphics card. A null size means it could not be read; zero means it was read as zero.</summary>
public sealed record GpuInfo(
    GpuVendor Vendor,
    string Name,
    long? TotalVramMib,
    long? FreeVramMib,
    bool IsBlackwell,
    bool IsIntegrated,
    int? Index = null)
{
    /// <summary>The PCI device id, which tells the chip. Null when it could not be read.</summary>
    public uint? DeviceId { get; init; }

    /// <summary>The first number of the NVIDIA driver version, 580 for 580.65.06. Null when it could not be read.</summary>
    public int? DriverMajor { get; init; }

    /// <summary>The whole NVIDIA driver version. Null when it could not be read.</summary>
    public Version? DriverVersion { get; init; }

    /// <summary>AMD ROCm ISA target from Linux KFD (for example gfx1100). Null when unavailable.</summary>
    public string? GfxTarget { get; init; }
}

/// <summary>What local AI needs to know about this PC. <see cref="Gpus"/> holds the strongest discrete card first.</summary>
public sealed record HardwareReport(
    HostOs Os,
    IReadOnlyList<GpuInfo> Gpus,
    long? TotalRamMib,
    long? AvailableRamMib)
{
    /// <summary>An x86 CPU with AVX2 and FMA, which running part of a model from RAM needs.</summary>
    public bool HasAvx2AndFma { get; init; }

    public int PhysicalCores { get; init; }

    /// <summary>The version of the Linux C library. Null on Windows and when it could not be read.</summary>
    public Version? Glibc { get; init; }

    /// <summary>Discrete before integrated, then the most VRAM; a card of unknown size follows the known ones.</summary>
    public static IReadOnlyList<GpuInfo> StrongestFirst(IEnumerable<GpuInfo> gpus) =>
        gpus.OrderBy(g => g.IsIntegrated).ThenByDescending(g => g.TotalVramMib ?? -1).ToList();
}

public interface IHardwareProbe
{
    /// <summary>Reads the hardware off the calling thread. Never throws: what cannot be read is null or absent.</summary>
    Task<HardwareReport> ReadAsync();
}
