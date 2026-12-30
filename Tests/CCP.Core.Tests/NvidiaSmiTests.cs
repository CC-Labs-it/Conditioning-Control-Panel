using System.Linq;
using ConditioningControlPanel.Services.LocalLlm;
using Xunit;

namespace CCP.Core.Tests;

public sealed class NvidiaSmiTests
{
    [Fact]
    public void CapturedLaptopLineGivesTheWholeCard()
    {
        // Captured 2026-12-22, driver 620.73.04.
        var gpu = Assert.Single(NvidiaSmi.Parse("0, 0x2D5810DE, 8151, 7707, 620.73.04, NVIDIA GeForce RTX 5070 Laptop GPU\n"));
        Assert.Equal(new GpuInfo(GpuVendor.Nvidia, "NVIDIA GeForce RTX 5070 Laptop GPU", 8151, 7707, true, false, 0)
            { DeviceId = 0x2d58, DriverMajor = 620, DriverVersion = new(620, 73, 4) }, gpu);
    }

    [Fact]
    public void MultiGpuKeepsEachCardsCudaIndexAcrossStrongestSort()
    {
        var gpus = HardwareReport.StrongestFirst(NvidiaSmi.Parse(
            "0, 0x250410DE, 12288, 11000, 580.95.05, NVIDIA GeForce RTX 3060\n"
            + "1, 0x2B8510DE, 32607, 31000, 580.95.05, NVIDIA GeForce RTX 5090\n"));
        Assert.Equal([1, 0], gpus.Select(g => g.Index));
        Assert.Equal("NVIDIA GeForce RTX 5090", gpus[0].Name);
    }

    [Fact]
    public void UnreadableSizesAreUnknownAndZeroStaysZero()
    {
        var gpus = NvidiaSmi.Parse("0, 0x270410DE, [N/A], [Not Supported], [N/A], NVIDIA GeForce RTX 4080\r\n1, 0x270410DE, 16376, 0, 535.183.01, NVIDIA GeForce RTX 4080\r\n");
        Assert.Null(gpus[0].TotalVramMib);
        Assert.Null(gpus[0].FreeVramMib);
        Assert.Null(gpus[0].DriverMajor);
        Assert.Equal(0, gpus[0].Index);
        Assert.Equal(1, gpus[1].Index);
        Assert.Equal(0, gpus[1].FreeVramMib);
        Assert.Equal(535, gpus[1].DriverMajor);
        Assert.Equal("NVIDIA GeForce RTX 4080", gpus[1].Name);
        Assert.All(gpus, g => Assert.False(g.IsBlackwell));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("No devices were found\n")]
    [InlineData("NVIDIA-SMI has failed because it couldn't communicate with the NVIDIA driver. Make sure that the latest NVIDIA driver is installed and running.\n")]
    [InlineData("0, [N/A], 8151, 7707, 620.73.04, NVIDIA GeForce RTX 5070\n")]
    [InlineData("0, 0x2D5810DE, 8151\n")]
    [InlineData("bad, 0x2D5810DE, 8151, 7707, 620.73.04, NVIDIA GeForce RTX 5070\n")]
    public void OtherTextGivesNoCards(string? output) => Assert.Empty(NvidiaSmi.Parse(output));

    [Theory]
    [InlineData(0x2882u, false)] // RTX 4060
    [InlineData(0x2b85u, true)]  // RTX 5090
    [InlineData(0x2f04u, true)]  // RTX 5070
    [InlineData(0x3000u, false)]
    public void BlackwellFollowsTheDeviceId(uint id, bool expected) => Assert.Equal(expected, NvidiaSmi.IsBlackwell(id));

    [Fact]
    public void StrongestDiscreteCardComesFirst()
    {
        static GpuInfo Gpu(string name, long? total, bool integrated = false) => new(GpuVendor.Unknown, name, total, null, false, integrated);
        var order = HardwareReport.StrongestFirst(new[]
        {
            Gpu("igpu with a large carve-out", 32768, true), Gpu("unknown", null), Gpu("small", 8192), Gpu("zero", 0), Gpu("large", 24576),
        });
        Assert.Equal(new[] { "large", "small", "zero", "unknown", "igpu with a large carve-out" }, order.Select(g => g.Name));
    }
}
