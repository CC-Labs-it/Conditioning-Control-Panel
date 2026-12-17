using System;
using System.IO;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The autostart entry every shell build reconciles must resolve inside the test host's
/// throwaway folders, never the developer's ~/.config/autostart. Row B258 c: this host runs on a
/// CCP_USERDATA_DIR sandbox, so the entry lives in that sandbox, as the Windows Startup shortcut does.
/// Runs alone: one test changes the process's sandbox variable for a moment.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class XdgConfigSandboxTests
{
    /// <summary>Row C76: only a value the profile resolver takes as a sandbox (rooted) moves the autostart entry and the
    /// launcher shortcuts; a blank or relative one is the real profile there, so they stay where the member's are,
    /// never in a folder under the working directory. Paths are only computed here, nothing is written.</summary>
    [Theory]
    [InlineData("relative-sandbox")]
    [InlineData("   ")]
    public void ABlankOrRelativeSandboxValueMovesNoEntry(string value)
    {
        Assert.Null(XdgAutostart.DirectoryOverride);
        var saved = Environment.GetEnvironmentVariable("CCP_USERDATA_DIR");
        var sandbox = typeof(LauncherShortcutWriter).GetMethod("Sandbox",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        try
        {
            Environment.SetEnvironmentVariable("CCP_USERDATA_DIR", value);
            var path = XdgAutostart.EntryPath;
            Assert.True(Path.IsPathRooted(path), path);
            Assert.DoesNotContain(Path.Combine(value, "shortcuts"), path);
            Assert.Null(sandbox.Invoke(null, new object[] { "Desktop" }));
            Assert.Null(sandbox.Invoke(null, new object[] { "applications" }));

            Environment.SetEnvironmentVariable("CCP_USERDATA_DIR", saved);   // the test host's rooted sandbox still moves both
            Assert.StartsWith(Path.GetFullPath(Path.Combine(saved!, "shortcuts")), Path.GetFullPath(XdgAutostart.EntryPath));
            Assert.Equal(Path.Combine(saved!, "shortcuts", "Desktop"), sandbox.Invoke(null, new object[] { "Desktop" }));
        }
        finally { Environment.SetEnvironmentVariable("CCP_USERDATA_DIR", saved); }
    }

    /// <summary>Row C80: the Windows Startup shortcut follows the same rule as C76's entries; a blank or relative value
    /// keeps the member's real Startup folder, a rooted sandbox still moves it. Paths only, nothing is written.</summary>
    [Theory]
    [InlineData("relative-sandbox")]
    [InlineData("   ")]
    public void ABlankOrRelativeSandboxValueKeepsTheRealStartupFolder(string value)
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Null(WindowsStartupShortcut.DirectoryOverride);
        var saved = Environment.GetEnvironmentVariable("CCP_USERDATA_DIR");
        try
        {
            Environment.SetEnvironmentVariable("CCP_USERDATA_DIR", value);
            Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.Startup), WindowsStartupShortcut.StartupFolder);

            Environment.SetEnvironmentVariable("CCP_USERDATA_DIR", saved);   // the test host's rooted sandbox still moves it
            Assert.Equal(Path.Combine(saved!, "shortcuts", "Startup"), WindowsStartupShortcut.StartupFolder);
        }
        finally { Environment.SetEnvironmentVariable("CCP_USERDATA_DIR", saved); }
    }

    [Fact]
    public void AutostartEntryResolvesUnderTheTestSandbox()
    {
        Assert.Null(XdgAutostart.DirectoryOverride);
        var sandbox = Environment.GetEnvironmentVariable("CCP_USERDATA_DIR");
        Assert.False(string.IsNullOrEmpty(sandbox));
        var path = Path.GetFullPath(XdgAutostart.EntryPath);
        Assert.StartsWith(Path.GetFullPath(Path.Combine(sandbox!, "shortcuts")) + Path.DirectorySeparatorChar, path);
        Assert.DoesNotContain(Path.GetFullPath(TestXdgConfigSandbox.Root), path);
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), path);
    }
}
