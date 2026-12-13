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
        Assert.Contains("nvh264sldec:1", rank);
        Assert.Contains("vah264dec:1", rank);
        Assert.Contains("vavp9alphadecodebin:1", rank);
        Assert.Contains("v4l2slh264dec:1", rank);
        Assert.Contains("v4l2h264dec:1", rank);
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

    [Theory]
    [InlineData("LIBGL_ALWAYS_SOFTWARE", "1")]
    [InlineData(LinuxWebKitEnv.DisableDmabuf, "1")]
    public void SoftwareOrNoDmabufDisablesGStreamerGlSinkUnlessUserSet(string envVar, string envVal)
    {
        Assert.Equal("1", LinuxWebKitEnv.DisableGstGlSinkDefault(n => n == envVar ? envVal : null, _ => false));
        Assert.Null(LinuxWebKitEnv.DisableGstGlSinkDefault(
            n => n == LinuxWebKitEnv.DisableGstGlSink ? "0" : (n == envVar ? envVal : null), _ => false));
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

    [Theory]
    [InlineData(null, null)]
    [InlineData(24, null)]
    [InlineData(60, null)]
    [InlineData(71, null)]
    [InlineData(75, null)]
    [InlineData(120, "60")]
    [InlineData(144, "72")]
    [InlineData(165, "55")]
    [InlineData(240, "60")]
    [InlineData(350, "70")]
    [InlineData(351, "117")]
    [InlineData(360, "60")]
    [InlineData(500, "100")]
    public void DisplayRefreshThrottlePicksCleanDivisorForRefreshRate(int? refreshHz, string? expected) =>
        Assert.Equal(expected, LinuxWebKitEnv.ChooseDisplayRefreshThrottleFps(refreshHz));

    [Fact]
    public void DisplayRefreshThrottleAppliesOnlyForForceShmAndRespectsUserOverride()
    {
        Assert.Null(LinuxWebKitEnv.DisplayRefreshThrottleFpsDefault(_ => null, p => p == "/sys/module/nvidia"));
        Assert.Equal("100", LinuxWebKitEnv.DisplayRefreshThrottleFpsDefault(_ => null, p => p == "/sys/module/nvidia", 500));
        Assert.Equal("72", LinuxWebKitEnv.DisplayRefreshThrottleFpsDefault(_ => null, p => p == "/sys/module/nvidia", 144));
        Assert.Equal("60", LinuxWebKitEnv.DisplayRefreshThrottleFpsDefault(n => n == LinuxWebKitEnv.ForceShm ? "1" : null, _ => false, 120));
        Assert.Null(LinuxWebKitEnv.DisplayRefreshThrottleFpsDefault(_ => null, p => p == "/sys/module/amdgpu", 500));
        Assert.Null(LinuxWebKitEnv.DisplayRefreshThrottleFpsDefault(n => n == LinuxWebKitEnv.DisableDmabuf ? "1" : null, p => p == "/sys/module/nvidia", 500));
        Assert.Null(LinuxWebKitEnv.DisplayRefreshThrottleFpsDefault(n => n == LinuxWebKitEnv.ForceShm ? "0" : null, p => p == "/sys/module/nvidia", 500));
        Assert.Null(LinuxWebKitEnv.DisplayRefreshThrottleFpsDefault(n => n == LinuxWebKitEnv.DisplayRefreshThrottleFps ? "30" : null, p => p == "/sys/module/nvidia", 500));
    }

    [Theory]
    [InlineData(500, 60, "100")]
    [InlineData(144, 60, "72")]
    [InlineData(120, 60, "60")]
    [InlineData(240, 60, "60")]
    [InlineData(60, 60, "60")]
    [InlineData(360, 60, "60")]
    [InlineData(165, 60, "165")]
    [InlineData(50, 60, null)]
    [InlineData(0, 60, null)]
    public void HighRateThrottlePicksSmallestCleanDivisorAtOrAboveTarget(int refreshHz, int minTarget, string? expected) =>
        Assert.Equal(expected, LinuxWebKitEnv.ChooseHighRateThrottleFps(refreshHz, minTarget));

    [Fact]
    public void HighRateThrottleDefaultNeverFallsBackTo20FpsAndRespectsUserOverride()
    {
        Assert.Equal("100", LinuxWebKitEnv.HighRateThrottleFpsDefault(_ => null, p => p == "/sys/module/nvidia", 500));
        Assert.Equal("72", LinuxWebKitEnv.HighRateThrottleFpsDefault(_ => null, p => p == "/sys/module/nvidia", 144));
        Assert.Null(LinuxWebKitEnv.HighRateThrottleFpsDefault(_ => null, p => p == "/sys/module/nvidia", null));
        Assert.Null(LinuxWebKitEnv.HighRateThrottleFpsDefault(_ => null, p => p == "/sys/module/amdgpu", 500));
        Assert.Null(LinuxWebKitEnv.HighRateThrottleFpsDefault(n => n == LinuxWebKitEnv.DisplayRefreshThrottleFps ? "125" : null, p => p == "/sys/module/nvidia", 500));
    }
}
