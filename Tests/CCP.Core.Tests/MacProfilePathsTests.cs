using System;
using System.IO;
using ConditioningControlPanel;
using Xunit;

namespace CCP.Core.Tests;

public sealed class MacProfilePathsTests
{
    [Fact]
    public void FreshProfilesUseApplicationSupportWithoutCreatingAnything()
    {
        var home = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "Test User");
        foreach (var name in new[] { PreviewProfile.WpfFolderName, PreviewProfile.FolderName })
        {
            var expected = Path.Combine(home, "Library", "Application Support", name);
            Assert.Equal(expected, MacProfilePaths.Resolve(home, "", name));
            Assert.Equal(expected, MacProfilePaths.Resolve(home, Path.Combine(home, ".local", "share"), name));
            Assert.False(Directory.Exists(home));
        }
    }

    [Fact]
    public void ExistingProfilesStayPutAndNewLogDirectoriesArePrivate()
    {
        var home = Directory.CreateTempSubdirectory("ccp-mac-profile-");
        try
        {
            var previous = Path.Combine(home.FullName, ".local", "share");
            var userData = Path.Combine(previous, PreviewProfile.WpfFolderName);
            Directory.CreateDirectory(userData);
            var marker = Path.Combine(userData, "saved");
            File.WriteAllText(marker, "kept");

            Assert.Equal(userData, MacProfilePaths.Resolve(home.FullName, previous, PreviewProfile.WpfFolderName));
            Assert.Equal("kept", File.ReadAllText(marker));
            if (OperatingSystem.IsMacOS())
            {
                var fresh = Path.Combine(home.FullName, "fresh");
                MacProfilePaths.CreateLogFolder(fresh);
                const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
                Assert.Equal(owner, File.GetUnixFileMode(fresh));
                Assert.Equal(owner, File.GetUnixFileMode(Path.Combine(fresh, "logs")));
                var previousMode = File.GetUnixFileMode(userData);
                MacProfilePaths.CreateLogFolder(userData);
                Assert.Equal(previousMode, File.GetUnixFileMode(userData));
            }
        }
        finally { home.Delete(recursive: true); }
    }

    [Fact]
    public void MissingHomeNeverFallsBackToTheWorkingDirectory()
    {
        foreach (var home in new[] { "", "relative", Path.GetPathRoot(Path.GetTempPath())! })
            Assert.Throws<InvalidOperationException>(() => MacProfilePaths.Resolve(home, "", PreviewProfile.WpfFolderName));
    }

    [Fact]
    public void ExplicitSandboxPathWinsAndInvalidOverridesAreRejected()
    {
        var profile = Path.Combine(Path.GetTempPath(), "isolated profile");
        Assert.Equal(profile, CorePaths.UserDataFor(profile));
        if (OperatingSystem.IsMacOS()) Assert.Throws<ArgumentException>(() => CorePaths.UserDataFor(""));
        Assert.Throws<ArgumentException>(() => CorePaths.UserDataFor("relative"));
        Assert.Throws<ArgumentException>(() => CorePaths.UserDataFor(Path.GetPathRoot(profile)));
    }
}
