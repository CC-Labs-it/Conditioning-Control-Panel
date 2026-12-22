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

    [Theory]
    [InlineData(0u, null)]
    [InlineData(100u, null)]
    [InlineData(90016u, null)]
    [InlineData(91600u, null)]
    [InlineData(90010u, "gfx90a")]
    [InlineData(100100u, "gfx1010")]
    [InlineData(100300u, "gfx1030")]
    [InlineData(110000u, "gfx1100")]
    [InlineData(110501u, "gfx1151")]
    [InlineData(120001u, "gfx1201")]
    public void KfdGfxTargetVersionDecodesWithHexMinorAndStepping(uint raw, string? expected) =>
        Assert.Equal(expected, HardwareProbe.DecodeGfxTarget(raw));

    [Fact]
    public void KfdTopologyMatchesAmdCardsByPciSkipsCpuNodesAndKeepsRocrIndex()
    {
        var drm = new Dictionary<string, string>
        {
            ["card0/vendor"] = "0x1002\n", ["card0/device"] = "0x150e\n", ["card0/revision"] = "0xc1\n",
            ["card0/uevent"] = "DRIVER=amdgpu\nPCI_SLOT_NAME=0000:0c:00.0\n",
            ["card0/mem_info_vram_total"] = "536870912\n", ["card0/mem_info_vram_used"] = "0\n",
            ["card1/vendor"] = "0x1002\n", ["card1/device"] = "0x744c\n", ["card1/revision"] = "0xc8\n",
            ["card1/uevent"] = "DRIVER=amdgpu\nPCI_SLOT_NAME=0000:03:00.0\n",
            ["card1/mem_info_vram_total"] = "25753026560\n", ["card1/mem_info_vram_used"] = "1073741824\n",
        };
        // Node 0 is CPU (simd_count 0), node 2 is iGPU (0000:0c:00.0 -> location_id 3072), node 10 is dGPU (0000:03:00.0 -> location_id 768).
        // Out-of-order node list checks numeric sorting (2 before 10), so iGPU gets ROCR index 0 and dGPU gets ROCR index 1.
        var kfd = new Dictionary<string, string>
        {
            ["0"] = "cpu_cores_count 16\nsimd_count 0\ngfx_target_version 0\n",
            ["10"] = "simd_count 96\ngfx_target_version 110000\ndomain 0\nlocation_id 768\nvendor_id 4098\ndevice_id 29772\ndrm_render_minor 129\n",
            ["2"] = "simd_count 16\ngfx_target_version 110500\ndomain 0\nlocation_id 3072\nvendor_id 4098\ndevice_id 5390\ndrm_render_minor 128\n",
        };
        IReadOnlyList<GpuInfo> Read(bool hasKfd) => HardwareProbe.Merge(HardwareProbe.FromSysfs(
            () => drm.Keys.Select(k => k.Split('/')[0]).Distinct(),
            (card, file) => drm.GetValueOrDefault($"{card}/{file}"), AmdNames,
            () => hasKfd, () => kfd.Keys, node => kfd.GetValueOrDefault(node)), Array.Empty<GpuInfo>());

        var withKfd = Read(hasKfd: true);
        Assert.Equal(("gfx1100", 1), (withKfd[0].GfxTarget, withKfd[0].Index));
        Assert.Equal(("gfx1150", 0), (withKfd[1].GfxTarget, withKfd[1].Index));

        var withoutKfd = Read(hasKfd: false);
        Assert.All(withoutKfd, g => Assert.Equal((null, null), (g.GfxTarget, g.Index)));
    }

    [Fact]
    public void KfdFallsBackToRenderMinorAndUniqueDeviceIdWithoutUevent()
    {
        var drm = new Dictionary<string, string>
        {
            ["card0/vendor"] = "0x1002\n", ["card0/device"] = "0x744c\n",
            ["card1/vendor"] = "0x1002\n", ["card1/device"] = "0x744c\n",
            ["card2/vendor"] = "0x1002\n", ["card2/device"] = "0x150e\n",
        };
        var kfd = new Dictionary<string, string>
        {
            ["1"] = "simd_count 96\ngfx_target_version 110000\nvendor_id 4098\ndevice_id 29772\ndrm_render_minor 128\n",
            ["2"] = "simd_count 96\ngfx_target_version 110001\nvendor_id 4098\ndevice_id 29772\ndrm_render_minor 129\n",
            ["3"] = "simd_count 16\ngfx_target_version 110501\nvendor_id 4098\ndevice_id 5390\ndrm_render_minor 130\n",
        };
        var gpus = HardwareProbe.FromSysfs(
            () => drm.Keys.Select(k => k.Split('/')[0]).Distinct(),
            (card, file) => drm.GetValueOrDefault($"{card}/{file}"), AmdNames,
            () => true, () => kfd.Keys, node => kfd.GetValueOrDefault(node),
            card => card == "card0" ? ["renderD128"] : card == "card1" ? ["renderD129"] : []);

        Assert.Equal(("gfx1100", 0), (gpus[0].GfxTarget, gpus[0].Index));
        Assert.Equal(("gfx1101", 1), (gpus[1].GfxTarget, gpus[1].Index));
        Assert.Equal(("gfx1151", 2), (gpus[2].GfxTarget, gpus[2].Index));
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
