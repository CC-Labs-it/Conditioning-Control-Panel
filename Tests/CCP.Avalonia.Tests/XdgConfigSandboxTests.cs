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
    /// <summary>Invalid sandbox paths must fail before resolving a real autostart or launcher entry.</summary>
    [Theory]
    [InlineData("relative-sandbox")]
    [InlineData("   ")]
    public void InvalidSandboxRejectsAutostartAndLauncherEntries(string value)
    {
        Assert.Null(XdgAutostart.DirectoryOverride);
        var saved = Environment.GetEnvironmentVariable("CCP_USERDATA_DIR");
        var sandbox = typeof(LauncherShortcutWriter).GetMethod("Sandbox",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.CreateDelegate<Func<string, string?>>();
        try
        {
            Environment.SetEnvironmentVariable("CCP_USERDATA_DIR", value);
            Assert.Throws<ArgumentException>(() => XdgAutostart.EntryPath);
            Assert.Throws<ArgumentException>(() => sandbox("Desktop"));
            Assert.Throws<ArgumentException>(() => sandbox("applications"));

            Environment.SetEnvironmentVariable("CCP_USERDATA_DIR", saved);   // the test host's rooted sandbox still moves both
            Assert.StartsWith(Path.GetFullPath(Path.Combine(saved!, "shortcuts")), Path.GetFullPath(XdgAutostart.EntryPath));
            Assert.Equal(Path.Combine(saved!, "shortcuts", "Desktop"), sandbox("Desktop"));
        }
        finally { Environment.SetEnvironmentVariable("CCP_USERDATA_DIR", saved); }
    }

    /// <summary>The Windows Startup folder follows the same sandbox rule.</summary>
    [Theory]
    [InlineData("relative-sandbox")]
    [InlineData("   ")]
    public void InvalidSandboxRejectsWindowsStartupFolder(string value)
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Null(WindowsStartupShortcut.DirectoryOverride);
        var saved = Environment.GetEnvironmentVariable("CCP_USERDATA_DIR");
        try
        {
            Environment.SetEnvironmentVariable("CCP_USERDATA_DIR", value);
            Assert.Throws<ArgumentException>(() => WindowsStartupShortcut.StartupFolder);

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
