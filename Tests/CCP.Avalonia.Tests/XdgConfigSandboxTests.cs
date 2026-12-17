using System;
using System.IO;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The autostart entry every shell build reconciles must resolve inside the test host's
/// throwaway folders, never the developer's ~/.config/autostart. Row B258 c: this host runs on a
/// CCP_USERDATA_DIR sandbox, so the entry lives in that sandbox, as the Windows Startup shortcut does.</summary>
public sealed class XdgConfigSandboxTests
{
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
