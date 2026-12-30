using System;
using System.Diagnostics;
using System.IO;
using Xunit;

namespace CCP.Avalonia.Tests;

// live-safety S18: Program.Main must put WEBKIT_DMABUF_RENDERER_FORCE_SHM=1 in the NATIVE environment (libc getenv is what
// WebKitGTK and its web process read; .NET keeps its own copy) on NVIDIA, and never over a value the user set.
// Runs the real Program.Main in a child process so the native setenv never touches this test host.
public class WebKitEnvStartupTests
{
    private static string[] Run(string nvidiaProbe, string? userName, string? userValue, string? userPulseProp = null, string? userAtBridge = null, string? userGstRank = null, string? userGstGlSink = null, string? userInvisibleVideo = null, string? userPlaybin3 = null, string? userLibglSoftware = null, string? userThrottleFps = null, string? refreshHz = null, bool webkitRace = false, string? userLcNumeric = null, string? userLcAll = null, string? userLcCtype = null)
    {
        var dir = AppContext.BaseDirectory;
        var info = new ProcessStartInfo(Path.GetFullPath(Path.Combine(
            System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), "../../..", "dotnet")))
        { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = dir };
        // The test's deps/runtimeconfig: CCP.Avalonia's own deps.json points at the NuGet cache, the test output holds the copies.
        foreach (var a in new[] { "exec", "--depsfile", Path.Combine(dir, "CCP.Avalonia.Tests.deps.json"),
                     "--runtimeconfig", Path.Combine(dir, "CCP.Avalonia.Tests.runtimeconfig.json") })
            info.ArgumentList.Add(a);
        info.ArgumentList.Add(Path.Combine(dir, "CCP.Avalonia.dll"));
        if (webkitRace) info.ArgumentList.Add("--webkit-race");
        info.ArgumentList.Add("--webkit-env-check");
        info.Environment["CCP_USERDATA_DIR"] = Path.Combine(Path.GetTempPath(), "ccp-webkit-env-" + Guid.NewGuid().ToString("N"));
        info.Environment["CCP_NVIDIA_PROBE"] = "/nonexistent " + nvidiaProbe;
        info.Environment.Remove("WEBKIT_DISABLE_DMABUF_RENDERER");
        info.Environment.Remove("WEBKIT_DMABUF_RENDERER_FORCE_SHM");
        if (userName != null) info.Environment[userName] = userValue;
        info.Environment.Remove("PULSE_PROP");
        if (userPulseProp != null) info.Environment["PULSE_PROP"] = userPulseProp;
        info.Environment.Remove("NO_AT_BRIDGE");
        if (userAtBridge != null) info.Environment["NO_AT_BRIDGE"] = userAtBridge;
        info.Environment.Remove("GST_PLUGIN_FEATURE_RANK");
        if (userGstRank != null) info.Environment["GST_PLUGIN_FEATURE_RANK"] = userGstRank;
        info.Environment.Remove("WEBKIT_GST_DISABLE_GL_SINK");
        if (userGstGlSink != null) info.Environment["WEBKIT_GST_DISABLE_GL_SINK"] = userGstGlSink;
        info.Environment.Remove("WEBKIT_GST_ALLOW_PLAYBACK_OF_INVISIBLE_VIDEOS");
        if (userInvisibleVideo != null) info.Environment["WEBKIT_GST_ALLOW_PLAYBACK_OF_INVISIBLE_VIDEOS"] = userInvisibleVideo;
        info.Environment.Remove("WEBKIT_GST_USE_PLAYBIN3");
        if (userPlaybin3 != null) info.Environment["WEBKIT_GST_USE_PLAYBIN3"] = userPlaybin3;
        info.Environment.Remove("LIBGL_ALWAYS_SOFTWARE");
        if (userLibglSoftware != null) info.Environment["LIBGL_ALWAYS_SOFTWARE"] = userLibglSoftware;
        info.Environment.Remove("WEBKIT_DISPLAY_REFRESH_THROTTLE_FPS");
        if (userThrottleFps != null) info.Environment["WEBKIT_DISPLAY_REFRESH_THROTTLE_FPS"] = userThrottleFps;
        info.Environment.Remove("CCP_DISPLAY_REFRESH_HZ");
        if (refreshHz != null) info.Environment["CCP_DISPLAY_REFRESH_HZ"] = refreshHz;
        info.Environment["CCP_DRM_DIR"] = "/nonexistent";
        info.Environment.Remove("LC_NUMERIC");
        if (userLcNumeric != null) info.Environment["LC_NUMERIC"] = userLcNumeric;
        info.Environment.Remove("LC_ALL");
        if (userLcAll != null) info.Environment["LC_ALL"] = userLcAll;
        info.Environment.Remove("LC_CTYPE");
        if (userLcCtype != null) info.Environment["LC_CTYPE"] = userLcCtype;
        using var proc = Process.Start(info)!;
        var stderr = proc.StandardError.ReadToEndAsync();
        var stdout = proc.StandardOutput.ReadToEnd();
        Assert.True(proc.WaitForExit(30000), "child did not exit");
        Assert.True(proc.ExitCode == 0, $"exit {proc.ExitCode}: {stderr.Result}");
        return stdout.Trim().Split('\n');
    }

    [Theory]
    // First output line: "<WEBKIT_DISABLE_DMABUF_RENDERER> <WEBKIT_DMABUF_RENDERER_FORCE_SHM>" as libc getenv sees them.
    [InlineData(true, null, null, "unset =1")]
    [InlineData(false, null, null, "unset unset")]
    [InlineData(true, "WEBKIT_DISABLE_DMABUF_RENDERER", "1", "=1 unset")]
    [InlineData(true, "WEBKIT_DISABLE_DMABUF_RENDERER", "0", "=0 unset")]
    [InlineData(true, "WEBKIT_DMABUF_RENDERER_FORCE_SHM", "0", "unset =0")]
    [InlineData(true, "WEBKIT_DMABUF_RENDERER_FORCE_SHM", "", "unset =")]
    public void StartupSetsTheNativeValueOnlyOnNvidiaAndKeepsTheUsers(bool nvidia, string? userName, string? user, string expected)
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("WebKitGTK and the libc environment are Linux only.");
        var probe = Path.GetTempFileName();
        try
        {
            if (!nvidia) File.Delete(probe);
            Assert.Equal(expected, Run(probe, userName, user)[0]);
        }
        finally { File.Delete(probe); }
    }

    // Live 2026-12-07: a muted clip in one game left WirePlumber's stored mute on "CCP.Avalonia", so Terms and
    // Conditioning's Web Audio stream started muted. The web process reads PULSE_PROP from the native environment.
    [Theory]
    [InlineData(null, "=state.restore-props=false")]
    [InlineData("media.role=game", "=media.role=game")]
    public void StartupStopsWirePlumberRestoringWebViewMuteAndKeepsTheUsers(string? user, string expected)
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("PulseAudio and the libc environment are Linux only.");
        Assert.Equal(expected, Run("/nonexistent", null, null, user)[1]);
    }

    // GTK's ATK bridge segfaulted the app in spi_register_object_to_path when the a11y bus refused it and a web game opened
    // (cores 2664541, 2684701): NO_AT_BRIDGE=1 in the native environment, unless the user set a value.
    [Theory]
    [InlineData(null, "=1")]
    [InlineData("0", "=0")]
    public void StartupDisablesTheAtkBridgeUnlessTheUserSetIt(string? user, string expected)
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("GTK's ATK bridge and the libc environment are Linux only.");
        Assert.Equal(expected, Run("/nonexistent", null, null, userAtBridge: user)[2]);
    }

    // Even when ApplyWebKitEnv touches no .NET env vars (PULSE_PROP already user-set, non-NVIDIA probe),
    // libc-only NO_AT_BRIDGE=1 must not leak into .NET's Process.Start environment.
    [Fact]
    public void StartupKeepsNoAtBridgeOutOfDotNetChildEnvironmentWhenApplyWebKitEnvIsANoOp()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("GTK's ATK bridge and the libc environment are Linux only.");
        var lines = Run("/nonexistent", userName: null, userValue: null, userPulseProp: "media.role=game", userAtBridge: null);
        Assert.Equal("=1", lines[2]);
        Assert.Equal("unset", lines[3]);
        Assert.Equal("unset", lines[4]);
        Assert.Equal("unset", lines[5]);
    }

    // #6454 review: a browser opened through xdg-open inherits .NET's environment copy, and with our PULSE_PROP in it
    // WirePlumber would ignore the volume or mute the user saved for that browser.
    [Theory]
    [InlineData(false, null, "=state.restore-props=false", "unset")]
    [InlineData(true, null, "=state.restore-props=false", "unset")]
    [InlineData(false, "media.role=game", "=media.role=game", "=media.role=game")]
    [InlineData(true, "media.role=game", "=media.role=game", "=media.role=game")]
    public void PulsePropStaysOutOfLaunchedProgramsUnlessTheUserSetIt(bool nvidia, string? user, string native, string child)
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("PulseAudio and the libc environment are Linux only.");
        var probe = Path.GetTempFileName();
        try
        {
            if (!nvidia) File.Delete(probe);
            var lines = Run(probe, null, null, user);
            Assert.Equal(nvidia ? "unset =1" : "unset unset", lines[0]);
            Assert.Equal(new[] { native, child }, new[] { lines[1], lines[6] });
        }
        finally { File.Delete(probe); }
    }

    [Fact]
    public void StartupDemotesGStreamerHwDecodersNativelyAndKeepsThemOutOfChildProcesses()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("GStreamer and the libc environment are Linux only.");
        var lines = Run("/nonexistent", null, null);
        Assert.Contains("nvh264dec:1", lines[7]);
        Assert.Contains("vah264dec:1", lines[7]);
        Assert.Equal("unset", lines[8]);
        Assert.Equal("unset", lines[9]);

        var custom = Run("/nonexistent", null, null, userGstRank: "nvh264dec:MAX");
        Assert.Equal("=nvh264dec:MAX", custom[7]);
        Assert.Equal("=nvh264dec:MAX", custom[8]);
    }

    [Theory]
    [InlineData(true, null, "=1")]
    [InlineData(false, null, "unset")]
    [InlineData(true, "0", "=0")]
    public void StartupDisablesGStreamerGlSinkOnlyOnNvidiaAndKeepsTheUsersValue(bool nvidia, string? user, string expected)
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("WebKitGTK and the libc environment are Linux only.");
        var probe = Path.GetTempFileName();
        try
        {
            if (!nvidia) File.Delete(probe);
            var lines = Run(probe, null, null, userGstGlSink: user);
            Assert.Equal(expected, lines[9]);
        }
        finally { File.Delete(probe); }
    }

    [Theory]
    [InlineData(null, "=1")]
    [InlineData("0", "=0")]
    public void StartupBypassesInvisibleVideoSuspendUnlessUserSet(string? user, string expected)
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("WebKitGTK and the libc environment are Linux only.");
        Assert.Equal(expected, Run("/nonexistent", null, null, userInvisibleVideo: user)[10]);
    }

    [Theory]
    [InlineData(null, "=1")]
    [InlineData("0", "=0")]
    public void StartupEnablesPlaybin3UnlessUserSet(string? user, string expected)
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("WebKitGTK and the libc environment are Linux only.");
        Assert.Equal(expected, Run("/nonexistent", null, null, userPlaybin3: user)[11]);
    }

    [Theory]
    [InlineData("1", null, null, "=1")]
    [InlineData(null, "WEBKIT_DISABLE_DMABUF_RENDERER", "1", "=1")]
    [InlineData("1", null, "0", "=0")]
    public void StartupDisablesGStreamerGlSinkUnderSoftwareGlOrDisabledDmabufUnlessUserSet(
        string? libglSoftware, string? userName, string? userValue, string expected)
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("WebKitGTK and the libc environment are Linux only.");
        var userGlSink = userName is null ? userValue : null;
        var dmabufName = userName == "WEBKIT_DISABLE_DMABUF_RENDERER" ? userName : null;
        var dmabufValue = dmabufName is null ? null : userValue;
        var lines = Run("/nonexistent", dmabufName, dmabufValue, userGstGlSink: userGlSink, userLibglSoftware: libglSoftware);
        Assert.Equal(expected, lines[9]);
    }

    [Theory]
    [InlineData(true, null, null, null, "unset", "unset")]
    [InlineData(true, null, "144", null, "=72", "unset")]
    [InlineData(true, null, "500", null, "=100", "unset")]
    [InlineData(false, null, "500", null, "unset", "unset")]
    [InlineData(true, "60", "500", null, "=60", "=60")]
    [InlineData(true, null, "500", "WEBKIT_DISABLE_DMABUF_RENDERER", "unset", "unset")]
    public void StartupThrottlesDisplayRefreshOnlyForForceShmAndKeepsOutOfChildProcesses(
        bool nvidia, string? userThrottle, string? refreshHz, string? disableName, string expectedNative, string expectedChild)
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("WebKitGTK and the libc environment are Linux only.");
        var probe = Path.GetTempFileName();
        try
        {
            if (!nvidia) File.Delete(probe);
            var lines = Run(probe, disableName, disableName is null ? null : "1", userThrottleFps: userThrottle, refreshHz: refreshHz);
            Assert.Equal(expectedNative, lines[12]);
            Assert.Equal(expectedChild, lines[13]);
        }
        finally { File.Delete(probe); }
    }

    [Fact]
    public void DrmRefreshProbeHandlesMissingDirectoryAndReadsRealHardwareWhenPresent()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("DRM is Linux only.");
        Assert.Null(ConditioningControlPanel.Avalonia.Program.ProbeDrmRefreshHz("/nonexistent-dri-" + Guid.NewGuid().ToString("N")));
        var emptyDir = Directory.CreateTempSubdirectory("ccp-empty-dri-");
        try { Assert.Null(ConditioningControlPanel.Avalonia.Program.ProbeDrmRefreshHz(emptyDir.FullName)); }
        finally { emptyDir.Delete(true); }

        if (Directory.Exists("/dev/dri"))
        {
            var hz = ConditioningControlPanel.Avalonia.Program.ProbeDrmRefreshHz();
            if (hz is { } active) Assert.InRange(active, 24, 1000);
        }
    }

    [Theory]
    [InlineData("500", "=100", "=100")]
    [InlineData("144", "=72", "=72")]
    [InlineData("120", "=60", "=60")]
    [InlineData(null, "=100", "unset")]
    public void WebKitRaceFlagUsesHighRateThrottleWhileMainProcessStaysAtDefault(string? refreshHz, string expectedMainThrottle, string expectedRaceThrottle)
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("WebKitGTK and the libc environment are Linux only.");
        var probe = Path.GetTempFileName();
        try
        {
            var mainLines = Run(probe, null, null, refreshHz: refreshHz ?? "500", webkitRace: false);
            Assert.Equal(expectedMainThrottle, mainLines[12]);

            var raceLines = Run(probe, null, null, refreshHz: refreshHz, webkitRace: true);
            Assert.Equal("unset =1", raceLines[0]);
            Assert.Equal("=1", raceLines[9]);
            Assert.Equal("=1", raceLines[10]);
            Assert.Equal("=1", raceLines[11]);
            Assert.Equal(expectedRaceThrottle, raceLines[12]);
            Assert.Equal("unset", raceLines[13]);
        }
        finally { File.Delete(probe); }
    }

    // GTK's gtk_init() calls setlocale(LC_ALL, ""), switching glibc LC_NUMERIC to comma-decimal locales (e.g. nl_NL.UTF-8)
    // and causing SkiaSharp's SKPath.ParseSvgPathData to return null on '.' decimals (crashing NeonTile/StreetStrip).
    [Theory]
    [InlineData("nl_NL.UTF-8", null, "=nl_NL.UTF-8", "unset")]
    [InlineData("de_DE.UTF-8", null, "=de_DE.UTF-8", "unset")]
    [InlineData(null, "nl_NL.UTF-8", "unset", "=nl_NL.UTF-8")]
    public void StartupPinsNativeLcNumericToCBeforeGtkInitWithoutChangingChildEnv(
        string? userLcNumeric, string? userLcAll, string expectedChildLcNumeric, string expectedNativeLcCtype)
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("GTK/glibc locale and SkiaSharp Linux natives are Linux only.");
        var lines = Run("/nonexistent", null, null, userLcNumeric: userLcNumeric, userLcAll: userLcAll);
        Assert.Equal("=C", lines[14]);
        Assert.Equal("unset", lines[15]);
        Assert.Equal(expectedChildLcNumeric, lines[16]);
        Assert.Equal(expectedNativeLcCtype, lines[17]);
        Assert.Equal("svg=ok", lines[18]);
    }
}
