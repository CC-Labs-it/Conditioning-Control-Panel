using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.LocalLlm;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class HardwareProbeTests
{
    private const string AmdNames = "# List of AMDGPU IDs\n1.0.0\n744C,\tC8,\tAMD Radeon RX 7900 XTX\n744C,\tCC,\tAMD Radeon RX 7900 XT\n150E,\tC1,\tAMD Radeon 890M Graphics\n";

    private static IReadOnlyList<GpuInfo> Sysfs(Dictionary<string, string> files) => HardwareProbe.FromSysfs(
        () => files.Keys.Select(k => k.Split('/')[0]).Append("card0-eDP-1").Distinct(),
        (card, file) => files.GetValueOrDefault($"{card}/{file}"), AmdNames);

    // The sysfs ids and the nvidia-smi line of the RTX 5070 laptop this was built on (2026-12-22).
    private static IReadOnlyList<GpuInfo> LaptopCards() => Sysfs(new()
    {
        ["card0/vendor"] = "0x10de\n", ["card0/device"] = "0x2d58\n",
        ["card1/vendor"] = "0x8086\n", ["card1/device"] = "0x7d67\n",
    });

    [Fact]
    public void LaptopListsTheDiscreteCardFirstAndOnce()
    {
        var gpus = HardwareProbe.Merge(LaptopCards(), NvidiaSmi.Parse("0, 0x2D5810DE, 8151, 7707, 620.73.04, NVIDIA GeForce RTX 5070 Laptop GPU\n"));
        Assert.Equal(new[]
        {
            new GpuInfo(GpuVendor.Nvidia, "NVIDIA GeForce RTX 5070 Laptop GPU", 8151, 7707, true, false, 0) { DeviceId = 0x2d58, DriverMajor = 620, DriverVersion = new(620, 73, 4) },
            new GpuInfo(GpuVendor.Intel, "Intel GPU 0x7d67", null, null, false, true) { DeviceId = 0x7d67 },
        }, gpus);
    }

    [Fact]
    public void WithoutNvidiaSmiTheCardStaysWithUnknownSizes()
    {
        var gpu = HardwareProbe.Merge(LaptopCards(), NvidiaSmi.Parse(null))[0];
        Assert.Equal(new GpuInfo(GpuVendor.Nvidia, "Nvidia GPU 0x2d58", null, null, true, false) { DeviceId = 0x2d58 }, gpu);
    }

    [Fact]
    public void AmdSizesAndNamesComeFromSysfs()
    {
        var gpus = HardwareProbe.Merge(Sysfs(new()
        {
            ["card0/vendor"] = "0x1002\n", ["card0/device"] = "0x150e\n", ["card0/revision"] = "0xc1\n",
            ["card0/mem_info_vram_total"] = "536870912\n", ["card0/mem_info_vram_used"] = "536870912\n",
            ["card1/vendor"] = "0x1002\n", ["card1/device"] = "0x744c\n", ["card1/revision"] = "0xc8\n",
            ["card1/mem_info_vram_total"] = "25753026560\n", ["card1/mem_info_vram_used"] = "1073741824\n",
            ["card2/vendor"] = "0x1af4\n", ["card2/device"] = "0x1050\n",
        }), Array.Empty<GpuInfo>());
        Assert.Equal(new[]
        {
            new GpuInfo(GpuVendor.Amd, "AMD Radeon RX 7900 XTX", 24560, 23536, false, false) { DeviceId = 0x744c },
            new GpuInfo(GpuVendor.Amd, "AMD Radeon 890M Graphics", 512, 0, false, true) { DeviceId = 0x150e },
        }, gpus);
    }

    [Fact]
    public void DxgiGivesTotalsLeavesFreeUnknownAndSkipsSoftware()
    {
        var gpus = HardwareProbe.Merge(HardwareProbe.FromDxgi(new RenderBudget.DxgiAdapter[]
        {
            new("AMD Radeon(TM) 780M Graphics", 0x1002, 0x15bf, 0, 512UL << 20),
            new("AMD Radeon RX 7900 XTX", 0x1002, 0x744c, 0, 24560UL << 20),
            new("Microsoft Basic Render Driver", 0x1414, 0x8c, 2),
        }), Array.Empty<GpuInfo>());
        Assert.Equal(new[]
        {
            new GpuInfo(GpuVendor.Amd, "AMD Radeon RX 7900 XTX", 24560, null, false, false) { DeviceId = 0x744c },
            new GpuInfo(GpuVendor.Amd, "AMD Radeon(TM) 780M Graphics", 512, null, false, true) { DeviceId = 0x15bf },
        }, gpus);
    }

    [Theory]
    [InlineData(0x8086, 0x4905, false)] // DG1
    [InlineData(0x8086, 0xe20b, false)] // Arc B580
    [InlineData(0x8086, 0xe223, false)] // Arc Pro B70
    [InlineData(0x8086, 0xb080, true)] // Panther Lake, Arc in name only
    [InlineData(0x1002, 0x1304, true)] // Kaveri
    [InlineData(0x1002, 0x131d, true)]
    [InlineData(0x1002, 0x9874, true)] // Carrizo
    [InlineData(0x1002, 0x98e4, true)] // Stoney
    [InlineData(0x1002, 0x9900, true)] // Trinity
    [InlineData(0x1002, 0x164d, true)] // Rembrandt
    [InlineData(0x1002, 0x164f, true)] // Phoenix
    [InlineData(0x1002, 0x7480, false)] // RX 7600
    public void IntegratedOrDiscreteComesFromTheDeviceId(int vendor, int device, bool integrated) =>
        Assert.Equal(integrated, Assert.Single(HardwareProbe.FromDxgi(
            new RenderBudget.DxgiAdapter[] { new("card", (uint)vendor, (uint)device, 0) })).IsIntegrated);

    [Fact]
    public async Task ToolThatIsMissingFailsOrHangsGivesNull()
    {
        Assert.Null(await HardwareProbe.RunAsync("/nonexistent/nvidia-smi", NvidiaSmi.Arguments, TimeSpan.FromSeconds(5)));
        if (OperatingSystem.IsWindows()) return;
        Assert.Equal("ok\n", await HardwareProbe.RunAsync("/bin/sh", new[] { "-c", "echo ok" }, TimeSpan.FromSeconds(10)));
        Assert.Null(await HardwareProbe.RunAsync("/bin/sh", new[] { "-c", "echo broken; exit 9" }, TimeSpan.FromSeconds(10)));
        var clock = Stopwatch.StartNew();
        Assert.Null(await HardwareProbe.RunAsync("/bin/sh", new[] { "-c", "echo half; sleep 30" }, TimeSpan.FromMilliseconds(300)));
        // The shell exits at once here, but its child keeps the output pipe open.
        Assert.Null(await HardwareProbe.RunAsync("/bin/sh", new[] { "-c", "sleep 30 &" }, TimeSpan.FromMilliseconds(300)));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), $"took {clock.Elapsed}");
    }

    [Fact]
    public void RamComesFromMeminfoAndIsUnknownWithoutIt()
    {
        Assert.Equal((31524L, 17540L), HardwareProbe.RamMib("MemTotal:       32280996 kB\nMemFree:          262580 kB\nMemAvailable:   17961528 kB\n"));
        Assert.Equal((null, null), HardwareProbe.RamMib(null));
    }

    [Fact]
    public void CoresAreCountedOnceForAllTheirThreads()
    {
        const string twoSockets = "physical id\t: 0\ncore id\t: 0\nphysical id\t: 0\ncore id\t: 0\nphysical id\t: 0\ncore id\t: 4\nphysical id\t: 1\ncore id\t: 0\n";
        Assert.Equal(3, HardwareProbe.LinuxCores(twoSockets));
        Assert.Null(HardwareProbe.LinuxCores(null));
        Assert.Null(HardwareProbe.LinuxCores("processor\t: 0\n"));   // some virtual machines say no more
    }

    [Fact]
    public async Task RealReadNeverThrows()
    {
        var report = await new HardwareProbe().ReadAsync();
        Assert.Equal(OperatingSystem.IsWindows() ? HostOs.Windows : OperatingSystem.IsLinux() ? HostOs.Linux : HostOs.Unknown, report.Os);
        Assert.True(report.TotalRamMib > 256);
        Assert.InRange(report.PhysicalCores, 1, Environment.ProcessorCount);
        Assert.True(report.AvailableRamMib is null || report.AvailableRamMib <= report.TotalRamMib);
    }
}
