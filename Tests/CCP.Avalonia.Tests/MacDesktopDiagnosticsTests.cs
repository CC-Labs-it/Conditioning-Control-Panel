using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

public class MacDesktopDiagnosticsTests
{
    [Fact]
    public void ProcessArchitectureDistinguishesTranslationFromNativeArm64()
    {
        Assert.Equal("Apple silicon native", MacPerf.Execution(Architecture.Arm64, null));
        Assert.Equal("Apple silicon via Rosetta 2", MacPerf.Execution(Architecture.X64, 1));
        Assert.DoesNotContain("Apple silicon", MacPerf.Execution(Architecture.X64, null));
        Assert.DoesNotContain("Apple silicon", MacPerf.Execution(Architecture.X64, 0));
    }

    [Fact]
    public void OnlyTheExplicitSettingCanStartPeriodicSampling()
    {
        Assert.Null(MacPerf.Start(null));
        Assert.Null(MacPerf.Start("true"));
        Assert.Null(MacPerf.Start("0"));
        if (!OperatingSystem.IsMacOS()) Assert.Null(MacPerf.Start("1"));
    }

    [Fact]
    public void CpuIsPerCoreAndBadIntervalsDoNotInventUsage()
    {
        Assert.Equal(150d, MacPerf.CorePercent(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(2)));
        Assert.Null(MacPerf.CorePercent(TimeSpan.FromSeconds(3), TimeSpan.Zero));
        Assert.Null(MacPerf.CorePercent(TimeSpan.FromSeconds(-1), TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void AnUnavailablePrivateCounterIsNeverReportedAsResidentMemory()
    {
        Assert.Equal("unavailable", MacPerf.FormatPrivate(0));
        Assert.Equal("unavailable", MacPerf.FormatPrivate(-1));
        Assert.Equal("324 MB", MacPerf.FormatPrivate(324L * 1024 * 1024));
    }

    [Fact]
    public void MemorySeparatesProcessResidentManagedAndMachineTotals()
    {
        const long mib = 1024 * 1024;
        Assert.Equal("rssMiB=300 managedMiB=40 physicalMiB=16384",
            MacPerf.FormatMemory(300 * mib, 40 * mib, 16384 * mib));
        Assert.Equal("rssMiB=? managedMiB=0 physicalMiB=?", MacPerf.FormatMemory(-1, 0, null));
        Assert.Equal("rssMiB=0 managedMiB=? physicalMiB=?", MacPerf.FormatMemory(0, -1, 0));
    }

    [Fact]
    public void UIStateUsesTheDarwinSchedulerScale()
    {
        Assert.Equal("UI thread waiting, recent CPU=12.5% of one core, suspend count=0",
            MacThreadFacts.Format(3, 125, 0));
        Assert.Contains("running, recent CPU=100.0%", MacThreadFacts.Format(1, 1000, 0));
        Assert.Contains("uninterruptible", MacThreadFacts.Format(4, 0, 0));
        Assert.Contains("unknown, recent CPU=?", MacThreadFacts.Format(99, -1, 0));
        Assert.Contains("UI thread state unavailable", MacThreadFacts.Describe(0));
    }

    [Fact]
    public void LiveThreadAndMemoryDiagnosticsStayLocalToTheProcess()
    {
        uint port = MacThreadFacts.CurrentThreadPort();
        if (!OperatingSystem.IsMacOS())
        {
            Assert.Equal(0u, port);
            Assert.Contains("thread counts unavailable", MacThreadFacts.Describe(port));
            return;
        }
        Assert.NotEqual(0u, port);
        var report = MacThreadFacts.Describe(port);
        Assert.Contains("recent CPU=", report);
        Assert.Contains(" threads in all", report);
        Assert.DoesNotContain("unknown", report);
        Assert.DoesNotContain("/", report);
        var stall = StallFacts.Now(GcMark.Now());
        Assert.Matches(@"rssMiB=\d+ managedMiB=\d+ physicalMiB=[1-9]\d*", stall);
        Assert.DoesNotContain("commit avail", stall);
        Assert.Contains("process=" + RuntimeInformation.ProcessArchitecture, MacPerf.RuntimeLine());
    }

    [Fact]
    public void ABundleUsesOnlyExecutableSiblingsAndTheResourceVlcTree()
    {
        string contents = Path.GetFullPath(Path.Combine("private-user", "Example.app", "Contents"));
        string bin = Path.Combine(contents, "MacOS");
        string lib = Path.Combine(contents, "Resources", "libvlc", "osx-arm64", "lib");
        bool Exists(string path) => Path.GetDirectoryName(path) == bin || path.StartsWith(lib + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        Assert.Empty(MacDependencies.Missing(bin + Path.DirectorySeparatorChar, Exists));
        var absent = new HashSet<string>
        {
            Path.Combine(bin, "libOpenCvSharpExtern.dylib"),
            Path.Combine(lib, "vlc", "plugins", "libauhal_plugin.dylib")
        };
        var missing = MacDependencies.Missing(bin, path => !absent.Contains(path));
        Assert.Equal(new[] { "libOpenCvSharpExtern.dylib", "libauhal_plugin.dylib" }, missing);
    }

    [Fact]
    public void ADevelopmentBuildChecksArm64AndSharedAssetsWithoutAcceptingX64()
    {
        string bin = Path.GetFullPath("private-user");
        string arm = Path.Combine(bin, "runtimes", "osx-arm64", "native");
        string shared = Path.Combine(bin, "runtimes", "osx", "native");
        string vlc = Path.Combine(bin, "libvlc", "osx-arm64", "lib") + Path.DirectorySeparatorChar;
        Assert.Empty(MacDependencies.Missing(bin, p => p.StartsWith(vlc, StringComparison.Ordinal) ||
            (Path.GetFileName(p) == "libSkiaSharp.dylib" ? Path.GetDirectoryName(p) == shared : Path.GetDirectoryName(p) == arm)));
        var missing = MacDependencies.Missing(bin, p => p.Contains("osx-x64", StringComparison.Ordinal));
        Assert.Contains("libvlc.dylib", missing);
        Assert.Contains("libonnxruntime.dylib", missing);
        Assert.Contains("libvmem_plugin.dylib", missing);
        Assert.All(missing, name => Assert.Equal(name, Path.GetFileName(name)));
    }
}
