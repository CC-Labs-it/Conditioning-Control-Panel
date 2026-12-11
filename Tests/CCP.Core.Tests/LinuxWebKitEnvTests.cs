using System.Collections.Generic;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Core.Tests;

// live-safety S18: on NVIDIA every WebKitGTK view stayed blank ("Failed to create GBM buffer"). FORCE_SHM keeps GPU
// rendering and shows the views (DISABLE_DMABUF_RENDERER=1 drew on the CPU, 2026-12-07). Set only on NVIDIA and never over the user.
public sealed class LinuxWebKitEnvTests
{
    [Theory]
    [InlineData("/proc/driver/nvidia/version")]
    [InlineData("/sys/module/nvidia")]
    public void NvidiaDriverWithNothingSetForcesSharedMemoryFrames(string probe) =>
        Assert.Equal("1", LinuxWebKitEnv.ForceShmDefault(_ => null, p => p == probe));

    [Fact]
    public void WithoutNvidiaTheEnvironmentIsLeftAlone() =>
        Assert.Null(LinuxWebKitEnv.ForceShmDefault(_ => null, p => p == "/sys/module/amdgpu" || p == "/sys/module/nouveau"));

    [Theory]
    [InlineData(LinuxWebKitEnv.DisableDmabuf, "0")]
    [InlineData(LinuxWebKitEnv.DisableDmabuf, "1")]
    [InlineData(LinuxWebKitEnv.DisableDmabuf, "")]
    [InlineData(LinuxWebKitEnv.ForceShm, "0")]
    [InlineData(LinuxWebKitEnv.ForceShm, "")]
    public void AValueTheUserSetWins(string name, string current)
    {
        var env = new Dictionary<string, string> { [name] = current };
        Assert.Null(LinuxWebKitEnv.ForceShmDefault(n => env.GetValueOrDefault(n), _ => true));
    }

    [Fact]
    public void WebViewStreamsSkipWirePlumberRestoreUnlessTheUserSetPulseProp()
    {
        Assert.Equal("state.restore-props=false", LinuxWebKitEnv.PulsePropDefault(null));
        Assert.Null(LinuxWebKitEnv.PulsePropDefault("media.role=game"));
    }

    [Fact]
    public void GStreamerHardwareDecodersAreDemotedToFallbackRankUnlessUserSet()
    {
        var rank = LinuxWebKitEnv.GstPluginFeatureRankDefault(null);
        Assert.NotNull(rank);
        Assert.Contains("nvh264dec:1", rank);
        Assert.Contains("vah264dec:1", rank);
        Assert.Contains("v4l2slh264dec:1", rank);
        Assert.Null(LinuxWebKitEnv.GstPluginFeatureRankDefault(""));
        Assert.Null(LinuxWebKitEnv.GstPluginFeatureRankDefault("nvh264dec:MAX"));
    }

    [Theory]
    [InlineData("/proc/driver/nvidia/version")]
    [InlineData("/sys/module/nvidia")]
    public void NvidiaDisablesGStreamerGlSinkUnlessUserSet(string probe)
    {
        Assert.Equal("1", LinuxWebKitEnv.DisableGstGlSinkDefault(_ => null, p => p == probe));
        Assert.Null(LinuxWebKitEnv.DisableGstGlSinkDefault(n => n == LinuxWebKitEnv.DisableGstGlSink ? "0" : null, p => p == probe));
        Assert.Null(LinuxWebKitEnv.DisableGstGlSinkDefault(_ => null, p => p == "/sys/module/amdgpu"));
    }

    [Fact]
    public void InvisibleVideoSuspendDeadlockIsBypassedUnlessUserSet()
    {
        Assert.Equal("1", LinuxWebKitEnv.AllowInvisibleVideoPlaybackDefault(null));
        Assert.Null(LinuxWebKitEnv.AllowInvisibleVideoPlaybackDefault("0"));
        Assert.Null(LinuxWebKitEnv.AllowInvisibleVideoPlaybackDefault(""));
    }

    [Fact]
    public void Playbin3IsEnabledForLocalHttpVideosUnlessUserSet()
    {
        Assert.Equal("1", LinuxWebKitEnv.UsePlaybin3Default(null));
        Assert.Null(LinuxWebKitEnv.UsePlaybin3Default("0"));
        Assert.Null(LinuxWebKitEnv.UsePlaybin3Default(""));
    }
}
