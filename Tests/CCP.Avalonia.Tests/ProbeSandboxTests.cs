using System;
using ConditioningControlPanel.Avalonia;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>B256: a probe switch ran on the real profile before the single-instance check, and --panic-check set its
/// sandbox only after the profile folder was resolved. The program's first line now gives a profile probe a fresh
/// folder when no sandbox is set; the Linux 3D game child, the env and tray checks and the WebView check are untouched.</summary>
public sealed class ProbeSandboxTests
{
    private const string Fresh = @"C:\temp\ccp-probe-1";
    private static string? For(string? userDataDir, params string[] args) => Program.ProbeSandbox(args, userDataDir, () => Fresh);

    [Theory]
    [InlineData("--panic-check")]
    [InlineData("--win-panic-check")]
    [InlineData("--smoke")]
    [InlineData("--render-all")]
    [InlineData("--perf-bench")]
    [InlineData("--speech-check")]
    public void AProfileProbeWithNoSandboxGetsAFreshFolder(string probe)
    {
        Assert.Equal(Fresh, For(null, probe, "x"));
        Assert.Equal(Fresh, For("", probe));
        Assert.Equal(Fresh, For("   ", probe));
        Assert.Equal(Fresh, For("relative", probe));   // A probe replaces a relative override before CorePaths validates it.
    }

    /// <summary>Only a profile probe with no sandbox is changed: the game child, the exempt checks, a plain start and
    /// a sandbox already set are left as they are.</summary>
    [Fact]
    public void OnlyAProfileProbeWithNoSandboxIsChanged()
    {
        Assert.Equal(Fresh, For(null, "--panic-check", "Pause"));
        foreach (var arg in new[] { "--webkit-race", "--webkit-env-check", "--tray-check", "--webview-check", "--verbose" })
            Assert.Null(For(null, arg));
        Assert.Null(For(null));
        Assert.Equal(OperatingSystem.IsWindows() ? null : Fresh, For(@"C:\sandbox", "--panic-check"));
        Assert.Null(For("/tmp/sandbox", "--smoke"));
    }
}
