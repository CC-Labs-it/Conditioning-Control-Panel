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

    // C73: relaunches of a hung copy started back to back. The first one released the send gate before it ended the
    // hung copy, so the next reached the hung copy, was dropped unanswered, read "no ack" as well and started without
    // the mutex: two copies on one profile. Now the queued relaunches reach the replacement and exit.
    // The "racing" probe holds a takeover's kill until a second takeover arrives (3 s at most), so the race is not
    // left to chance. Windows only: the probe's named event exists there.
    [Fact]
    public async Task RelaunchesOfAHungCopyLeaveOneCopyOnTheProfile()
    {
        if (!OperatingSystem.IsWindows()) return;
        await WithProbes(async (copyBuild, start, root) =>
        {
            var build = copyBuild("build", null);
            var profile = Path.Combine(root, "profile-a");
            var hung = await start(build, profile, "wedged", "READY");
            var launches = await Task.WhenAll(
                start(build, profile, "racing", "READY|ACKED"),
                start(build, profile, "racing", "READY|ACKED"),
                start(build, profile, "racing", "READY|ACKED"));
            Assert.True(hung.WaitForExit(5000));
            // A launch that ended was handed over and exited on its own (code 0); a takeover that ran beside the first
            // one either starts a second copy or ends the replacement (killed, not 0).
            var survivors = new List<Process>();
            foreach (var launch in launches)
            {
                if (!launch.WaitForExit(5000)) survivors.Add(launch);
                else Assert.Equal(0, launch.ExitCode);
            }
            var survivor = Assert.Single(survivors);
            // The survivor owns the mutex and answers: a later relaunch is handed over and exits.
            var relaunch = await start(build, profile, "healthy", "ACKED");
            Assert.True(relaunch.WaitForExit(5000));
            Assert.False(survivor.HasExited);
        });
    }

    // C79 (case B of the HOTFIX-P second read): a hung copy that cannot be ended, here one running from another build
    // folder on the same profile. The first relaunch still starts beside it, without the mutex, as it always did; every
    // relaunch after it ran as one more copy without the mutex. Now those exit with 0 and one copy stays beside it.
    // Row C89 (P1): and each of them was handed to that copy, which showed it; before, the copy never listened.
    [Fact]
    public async Task RelaunchesBesideAHungCopyThatCannotBeEndedLeaveOneCopy()
    {
        await WithProbes(async (copyBuild, start, root) =>
        {
            var build = copyBuild("build", null);
            var otherBuild = copyBuild("other-build", null);
            var profile = Path.Combine(root, "profile-a");
            var hung = await start(otherBuild, profile, "wedged", "READY");
            var first = await start(build, profile, "healthy", "READY");    // the first relaunch still runs
            var second = await start(build, profile, "healthy", "ACKED");
            var third = await start(build, profile, "healthy", "ACKED");
            Assert.True(second.WaitForExit(5000));
            Assert.Equal(0, second.ExitCode);
            Assert.True(third.WaitForExit(5000));
            Assert.Equal(0, third.ExitCode);
            Assert.Equal("SHOWN", await NextLine(first));
            Assert.Equal("SHOWN", await NextLine(first));
            Assert.False(first.HasExited);
            Assert.False(hung.HasExited);
        });
    }

    // Row C89 (P2): the copy without the mutex ended from outside (here the test ends its own child): the next relaunch
    // takes the marker it held and runs as that copy, and a further relaunch is handed to it and shown.
    [Fact]
    public async Task AnEndedCopyWithoutTheMutexLetsTheNextRelaunchRun()
    {
        await WithProbes(async (copyBuild, start, root) =>
        {
            var build = copyBuild("build", null);
            var otherBuild = copyBuild("other-build", null);
            var profile = Path.Combine(root, "profile-a");
            var hung = await start(otherBuild, profile, "wedged", "READY");
            var first = await start(build, profile, "healthy", "READY");
            first.Kill();
            Assert.True(first.WaitForExit(5000));
            var next = await start(build, profile, "healthy", "READY");
            var further = await start(build, profile, "healthy", "ACKED");
            Assert.True(further.WaitForExit(5000));
            Assert.Equal(0, further.ExitCode);
            Assert.Equal("SHOWN", await NextLine(next));
            Assert.False(next.HasExited);
            Assert.False(hung.HasExited);
        });
    }

    // Row C89 (P3): a copy without the mutex that does not answer is ended by the next relaunch, with the takeover's own
    // proof (same executable, same path, its tagged profile marker); the hung original and the relaunch stay.
    [Fact]
    public async Task AHungCopyWithoutTheMutexIsEndedByTheNextRelaunch()
    {
        await WithProbes(async (copyBuild, start, root) =>
        {
            var build = copyBuild("build", null);
            var otherBuild = copyBuild("other-build", null);
            var profile = Path.Combine(root, "profile-a");
            var hung = await start(otherBuild, profile, "wedged", "READY");
            var unowned = await start(build, profile, "wedged", "READY");   // runs without the mutex, never answers
            var next = await start(build, profile, "healthy", "READY");
            Assert.True(unowned.WaitForExit(5000));
            Assert.False(hung.HasExited);
            Assert.False(next.HasExited);
        });
    }

    // Row C89 (P4): a copy without the mutex from ANOTHER folder is never ended: the relaunch runs beside it, and the
    // copy and the hung original stay.
    [Fact]
    public async Task ACopyWithoutTheMutexFromAnotherFolderIsNeverEnded()
    {
        await WithProbes(async (copyBuild, start, root) =>
        {
            var build = copyBuild("build", null);
            var otherBuild = copyBuild("other-build", null);
            var unownedBuild = copyBuild("unowned-build", null);
            var profile = Path.Combine(root, "profile-a");
            var hung = await start(otherBuild, profile, "wedged", "READY");
            var unowned = await start(unownedBuild, profile, "wedged", "READY");
            var next = await start(build, profile, "healthy", "READY");
            Assert.False(unowned.HasExited);
            Assert.False(hung.HasExited);
            Assert.False(next.HasExited);
        });
    }

    static Task<string?> NextLine(Process probe) => probe.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20));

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
            // "READY|ACKED" accepts either first line.
            Assert.Contains(await proc.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)), expected.Split('|'));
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
