using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace CCP.Avalonia.Tests;

public class SingleInstanceProcessTests
{
    // WPF App.xaml.cs:2147-2154,4157-4217: kill this build, reclaim the mutex, answer relaunches.
    // The linked production gate runs in child apphosts. KillStale is never replaced.
    // B251: the Windows installer installs the app as ConditioningControlPanel.exe; the takeover must work under that
    // name too, and still spare another folder, another profile and an unidentified copy of the same name.
    [Theory]
    [InlineData("CCP.Avalonia")]
    [InlineData("ConditioningControlPanel")]
    public async Task RealTakeoverKillsOnlyTheSameBuildAndProfile(string exeName)
    {
        // Linux reads a process name from a 15-character kernel field and its launchers use the assembly name.
        if (exeName != "CCP.Avalonia" && !OperatingSystem.IsWindows()) return;
        await WithProbes(TakeoverKillsOnlyTheSameBuildAndProfile, exeName);
    }

    static async Task TakeoverKillsOnlyTheSameBuildAndProfile(Func<string, string?, string> copyBuild,
        Func<string, string, string, string, Task<Process>> start, string root)
    {
        var build = copyBuild("build", null);
        var otherBuild = copyBuild("other-build", null);
        var profile = Path.Combine(root, "profile-a");
        var primary = await start(build, profile, "wedged", "READY");
        var otherProfile = await start(build, Path.Combine(root, "profile-b"), "healthy", "READY");
        var unrelatedBuild = await start(otherBuild, profile, "marker", "READY");
        var unidentified = await start(build, profile, "unknown", "READY");
        var takeover = await start(build, profile, "healthy", "READY");
        if (!primary.WaitForExit(5000))
        {
            takeover.Kill();
            takeover.WaitForExit(5000);
            Assert.Fail("The stale primary was not terminated: " + await takeover.StandardError.ReadToEndAsync());
        }
        Assert.False(otherProfile.HasExited);
        Assert.False(unrelatedBuild.HasExited);
        Assert.False(unidentified.HasExited);
        var relaunch = await start(build, profile, "healthy", "ACKED");
        Assert.True(relaunch.WaitForExit(5000));
        Assert.False(takeover.HasExited); // The replacement owns the gate and answers the relaunch.
    }

    // Preview 1216 on Linux: the new build unpacked beside a running 1215 handed its launch to the old copy and ended.
    [Theory]
    [InlineData("healthy")]
    [InlineData("frozen")]
    public async Task ANewerBuildClosesAnOlderCopyOfTheSameProfile(string state)
    {
        if (!OperatingSystem.IsLinux()) return;   // Setup closes the old app on Windows
        await WithProbes(async (copyBuild, start, root) =>
        {
            var older = copyBuild("older", "7.4.8.1216");
            var newer = copyBuild("newer", "7.4.8.1217");
            var profile = Path.Combine(root, "profile-a");
            var primary = await start(older, profile, state, "READY");
            var otherProfile = await start(older, Path.Combine(root, "profile-b"), "healthy", "READY");
            var takeover = await start(newer, profile, "healthy", "READY");
            Assert.True(primary.HasExited);
            Assert.False(otherProfile.HasExited);
            // An older build never pushes a newer one out: its launch is handed over as before.
            var stale = await start(older, profile, "healthy", "ACKED");
            Assert.True(stale.WaitForExit(5000));
            Assert.False(takeover.HasExited);
        });
    }

    static async Task WithProbes(Func<Func<string, string?, string>, Func<string, string, string, string, Task<Process>>, string, Task> body,
        string exeName = "CCP.Avalonia")
    {
        var source = Path.Combine(AppContext.BaseDirectory, "SingleInstanceProbe");
        var root = Path.Combine(Path.GetTempPath(), "ccp-instance-" + Guid.NewGuid().ToString("N"));
        var children = new List<Process>();
        var probe = OperatingSystem.IsWindows() ? "CCP.Avalonia.exe" : "CCP.Avalonia";
        var app = OperatingSystem.IsWindows() ? exeName + ".exe" : exeName;
        Directory.CreateDirectory(root);
        string CopyBuild(string name, string? number)
        {
            var dir = Path.Combine(root, name);
            Directory.CreateDirectory(dir);
            foreach (var file in Directory.GetFiles(source))
            {
                // The apphost is copied under the name under test, as the installer's DestName does.
                var fileName = Path.GetFileName(file);
                var dest = Path.Combine(dir, fileName == probe ? app : fileName);
                File.Copy(file, dest);
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(dest, File.GetUnixFileMode(file));
            }
            if (number != null) File.WriteAllText(Path.Combine(dir, "build.txt"), number);
            return Path.Combine(dir, app);
        }
        async Task<Process> Start(string executable, string profile, string mode, string expected)
        {
            var info = new ProcessStartInfo(executable) { RedirectStandardInput = true, RedirectStandardOutput = true,
                RedirectStandardError = true, UseShellExecute = false };
            info.Environment["DOTNET_ROOT"] = Path.GetFullPath(Path.Combine(
                System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), "../../.."));
            info.ArgumentList.Add(mode);
            info.Environment["CCP_USERDATA_DIR"] = profile;
            var proc = Process.Start(info)!;
            children.Add(proc);
            Assert.Equal(expected, await proc.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)));
            return proc;
        }
        try
        {
            await body(CopyBuild, Start, root);
        }
        finally
        {
            foreach (var child in children)
            {
                if (!child.HasExited) { child.Kill(); child.WaitForExit(5000); }
                child.Dispose();
            }
            Directory.Delete(root, recursive: true);
        }
    }
}
