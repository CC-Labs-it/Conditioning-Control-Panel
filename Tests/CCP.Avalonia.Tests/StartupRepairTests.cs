using System;
using System.IO;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

public class StartupRepairTests
{
    [Fact]
    public void OnlyMissingTargetIsReplaced()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Directory.CreateTempSubdirectory();
        var original = WindowsStartupShortcut.DirectoryOverride;
        WindowsStartupShortcut.DirectoryOverride = folder.FullName;
        try
        {
            var link = SessionAutostart.EntryPath;
            var other = Path.Combine(folder.FullName, "other.exe");
            File.WriteAllText(other, "");
            ShellLinkFile.Save(link, other, folder.FullName, "test", "--startup");
            SessionAutostart.RepairMissingTarget();
            Assert.Equal(other, ShellLinkFile.Read(link).Target, ignoreCase: true);
            File.Delete(other);
            SessionAutostart.RepairMissingTarget();
            Assert.Equal(Environment.ProcessPath, ShellLinkFile.Read(link).Target, ignoreCase: true);
            Assert.True(SessionAutostart.SetStartupState(false));
            Assert.False(File.Exists(link));
        }
        finally
        {
            WindowsStartupShortcut.DirectoryOverride = original;
            folder.Delete(true);
        }
    }
}
