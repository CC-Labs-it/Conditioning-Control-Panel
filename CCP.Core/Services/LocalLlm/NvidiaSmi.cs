using System;
using System.Collections.Generic;
using System.Globalization;

namespace ConditioningControlPanel.Services.LocalLlm;

/// <summary>The nvidia-smi query and the parser for its answer. The head runs the tool.</summary>
public static class NvidiaSmi
{
    // The name comes last, so a comma inside it cannot shift the numbers.
    public static readonly IReadOnlyList<string> Arguments = new[]
    {
        "--query-gpu=index,pci.device_id,memory.total,memory.free,driver_version,name", "--format=csv,noheader,nounits",
    };

    /// <summary>One card per valid line; error text and unreadable lines are skipped, "[N/A]" sizes are null.</summary>
    public static IReadOnlyList<GpuInfo> Parse(string? output)
    {
        var gpus = new List<GpuInfo>();
        foreach (var line in (output ?? "").Split('\n'))
        {
            var f = line.Split(',', 6, StringSplitOptions.TrimEntries);
            if (f.Length < 6 || f[5].Length == 0
                || !int.TryParse(f[0], NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                || !f[1].StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                || !uint.TryParse(f[1].AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id)) continue;
            // The device id is the high half, NVIDIA's vendor id 10DE the low half.
            gpus.Add(new GpuInfo(GpuVendor.Nvidia, f[5], Mib(f[2]), Mib(f[3]), IsBlackwell(id >> 16), IsIntegrated: false, Index: index)
            {
                DeviceId = id >> 16,
                DriverMajor = int.TryParse(f[4].Split('.')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major) ? major : null,
                DriverVersion = Version.TryParse(f[4], out var driver) ? driver : null,
            });
        }
        return gpus;
    }

    /// <summary>PCI device ids 2900 to 2FFF are Blackwell (RTX 50 and its workstation cards); Ada ends at 28FF.</summary>
    public static bool IsBlackwell(uint deviceId) => deviceId is >= 0x2900 and <= 0x2fff;

    private static long? Mib(string value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var mib) ? mib : null;
}
