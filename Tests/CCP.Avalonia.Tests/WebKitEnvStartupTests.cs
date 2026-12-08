using System;
using System.Diagnostics;
using System.IO;
using Xunit;

namespace CCP.Avalonia.Tests;

// live-safety S18: Program.Main must put WEBKIT_DISABLE_DMABUF_RENDERER=1 in the NATIVE environment (libc getenv is what
// WebKitGTK and its web process read; .NET keeps its own copy) on NVIDIA, and never over a value the user set.
// Runs the real Program.Main in a child process so the native setenv never touches this test host.
public class WebKitEnvStartupTests
{
    private static string[] Run(string nvidiaProbe, string? userValue, string? userPulseProp = null)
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
        info.ArgumentList.Add("--webkit-env-check");
        info.Environment["CCP_USERDATA_DIR"] = Path.Combine(Path.GetTempPath(), "ccp-webkit-env-" + Guid.NewGuid().ToString("N"));
        info.Environment["CCP_NVIDIA_PROBE"] = "/nonexistent " + nvidiaProbe;
        info.Environment.Remove("WEBKIT_DISABLE_DMABUF_RENDERER");
        if (userValue != null) info.Environment["WEBKIT_DISABLE_DMABUF_RENDERER"] = userValue;
        info.Environment.Remove("PULSE_PROP");
        if (userPulseProp != null) info.Environment["PULSE_PROP"] = userPulseProp;
        using var proc = Process.Start(info)!;
        var stderr = proc.StandardError.ReadToEndAsync();
        var stdout = proc.StandardOutput.ReadToEnd();
        Assert.True(proc.WaitForExit(30000), "child did not exit");
        Assert.True(proc.ExitCode == 0, $"exit {proc.ExitCode}: {stderr.Result}");
        return stdout.Trim().Split('\n');
    }

    [Theory]
    [InlineData(true, null, "=1")]
    [InlineData(false, null, "unset")]
    [InlineData(true, "0", "=0")]
    [InlineData(true, "", "=")]
    public void StartupSetsTheNativeValueOnlyOnNvidiaAndKeepsTheUsers(bool nvidia, string? user, string expected)
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("WebKitGTK and the libc environment are Linux only.");
        var probe = Path.GetTempFileName();
        try
        {
            if (!nvidia) File.Delete(probe);
            Assert.Equal(expected, Run(probe, user)[0]);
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
        Assert.Equal(expected, Run("/nonexistent", null, user)[1]);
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
            var lines = Run(probe, null, user);
            Assert.Equal(nvidia ? "=1" : "unset", lines[0]);
            Assert.Equal(new[] { native, child }, lines[1..]);
        }
        finally { File.Delete(probe); }
    }
}
