using System;
using System.IO;
using System.Text.Json;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Core.Tests;

public sealed class MacReleaseTests
{
    private const string Image = "CCP.Avalonia-osx-arm64.dmg";

    private static object Release(string tag, string name = Image, bool beta = false, bool draft = false,
        string state = "uploaded", long size = 123) => new
    {
        tag_name = tag, draft, prerelease = beta, body = "test notes",
        html_url = "https://example.invalid/untrusted",
        assets = new[] { new { name, size, state, browser_download_url = "https://example.invalid/binary" } }
    };

    [Fact]
    public void MixedFeedUsesTheMacImageAndCanonicalPageOnly()
    {
        var feed = JsonSerializer.Serialize(new[]
        {
            Release("v99.1.0", "ConditioningControlPanel-99.1.0-Setup.exe"),
            Release("v92.0.0", "ConditioningControlPanel-92.0.0-linux-x64.tar.gz"),
            Release("v91.0.0", draft: true),
            Release("v9.2.0-macos-beta2", beta: true),
            Release("v9.2.0-macos-beta1", beta: true),
            Release("v9.0.0", "ConditioningControlPanel-9.0.0-osx-arm64.dmg"),
            Release("v8.9.9")
        });
        var stable = ReleaseFeed.PickMacRelease(feed, false);
        Assert.NotNull(stable);
        Assert.Equal(new Version(9, 0, 0), stable.Version);
        Assert.Equal(ReleaseLinks.ReleasesListUrl + "/tag/v9.0.0", stable.PageUrl);
        Assert.Equal("test notes", stable.Notes);
        Assert.Equal(123L, stable.Size);
        Assert.Equal("v9.2.0-macos-beta2", ReleaseFeed.PickMacRelease(feed, true)?.Tag);
        Assert.Equal("v92.0.0", ReleaseFeed.PickLinuxRelease(feed, true)?.Tag);
    }

    [Theory]
    [InlineData("CCP.Avalonia-osx-x64.dmg")]
    [InlineData("CCP.Avalonia-osx-arm64.dmg.sha256")]
    [InlineData("CCP.Avalonia-osx-arm64.zip")]
    [InlineData("Other-osx-arm64.dmg")]
    [InlineData("ConditioningControlPanel-8.1.0-osx-arm64.dmg")]
    [InlineData("audio-base.zip")]
    [InlineData("bundle.zip")]
    public void OtherAssetsCannotTriggerAnOffer(string name) =>
        Assert.Null(ReleaseFeed.PickMacRelease(JsonSerializer.Serialize(new[] { Release("v8.0.0", name) }), true));

    [Fact]
    public void RejectsIncompleteUploadsBadTagsAndDrafts()
    {
        var feed = JsonSerializer.Serialize(new[]
        {
            Release("v9.0.0", size: 0), Release("v9.1.0", state: "open"),
            Release("v9.2.0", draft: true), Release("v9.3.0/../../settings"),
            Release("assets-v9.4.0"), Release("v9.5.0-beta", beta: true)
        });
        Assert.Null(ReleaseFeed.PickMacRelease(feed, false));
        Assert.Null(ReleaseFeed.PickMacRelease("[]", true));
    }
}

public sealed class MacPackLayoutTests
{
    private const string Pointer = "version https://git-lfs.github.com/spec/v1\noid sha256:fixture\nsize 100\n";

    [Fact]
    public void ApphostAndResolvedAssemblyUseTheSameReadOnlyResourceRoot()
    {
        var temp = Directory.CreateTempSubdirectory("ccp-mac-layout-");
        try
        {
            var contents = temp.CreateSubdirectory("CCP.Avalonia.app").CreateSubdirectory("Contents");
            var mac = contents.CreateSubdirectory("MacOS").FullName + Path.DirectorySeparatorChar;
            var resources = contents.CreateSubdirectory("Resources").FullName + Path.DirectorySeparatorChar;
            Assert.Equal(mac, MacPackLayout.InstallRoot(mac));
            File.WriteAllText(Path.Combine(contents.FullName, "Info.plist"), "fixture");
            File.WriteAllText(Path.Combine(resources, "CCP.Avalonia.dll"), "fixture");
            Assert.Equal(resources, MacPackLayout.InstallRoot(mac));
            Assert.Equal(resources, MacPackLayout.InstallRoot(resources));
            Assert.Equal(temp.FullName, MacPackLayout.InstallRoot(temp.FullName));
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public void AnLfsPointerCannotDisableThePackService()
    {
        var temp = Directory.CreateTempSubdirectory("ccp-mac-media-");
        try
        {
            var audio = temp.CreateSubdirectory(Path.Combine("Resources", "sounds", "flashes_audio"));
            for (var n = 0; n < 24; n++)
                File.WriteAllText(Path.Combine(audio.FullName, n + ".mp3"), "fixture");
            var last = Path.Combine(audio.FullName, "last.MP3");
            File.WriteAllText(last, Pointer);
            Assert.False(ReleaseContentService.HasBundledAudio(temp.FullName, mac: true));
            Assert.True(ReleaseContentService.HasBundledAudio(temp.FullName, mac: false));
            File.WriteAllText(last, "fixture");
            Assert.True(ReleaseContentService.HasBundledAudio(temp.FullName, mac: true));
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public void EmptyFoldersFinderFilesAndPlaceholdersAreNotLooseMedia()
    {
        var temp = Directory.CreateTempSubdirectory("ccp-mac-loose-");
        try
        {
            var dir = temp.CreateSubdirectory(Path.Combine("Resources", "sounds"));
            var installed = Path.Combine(dir.FullName, "installed.mp3");
            var downloaded = Path.Combine(dir.FullName, "downloaded.mp3");
            File.WriteAllText(Path.Combine(dir.FullName, ".DS_Store"), "metadata");
            File.WriteAllText(downloaded, Pointer);
            Assert.False(File.Exists(MacPackLayout.Resolve(installed, downloaded, "missing")));
            File.WriteAllText(installed, Pointer);
            Assert.False(MacPackLayout.HasLoosePayload(temp.FullName));
            Assert.False(File.Exists(MacPackLayout.Resolve(installed, downloaded, "missing")));
            File.WriteAllText(downloaded, "fixture");
            Assert.True(MacPackLayout.HasLoosePayload(temp.FullName));
            Assert.Equal(downloaded, MacPackLayout.Resolve(installed, downloaded, "missing"));
            File.WriteAllText(installed, "fixture");
            Assert.Equal(installed, MacPackLayout.Resolve(installed, downloaded, "missing"));
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public void TheManifestAndExtractedArchiveAgreeOnDirectorySeparators()
    {
        var temp = Directory.CreateTempSubdirectory("ccp-mac-content-");
        try
        {
            var mod = Path.Combine(temp.CreateSubdirectory("packs").FullName, "sample.ccpmod");
            Assert.False(MacPackLayout.HasArchive(temp.FullName, "packs/sample.ccpmod"));
            File.WriteAllText(mod, Pointer);
            Assert.False(MacPackLayout.HasArchive(temp.FullName, "packs/sample.ccpmod"));
            File.WriteAllText(mod, "fixture");
            Assert.True(MacPackLayout.HasArchive(temp.FullName, @"packs\sample.ccpmod"));
            Assert.True(MacPackLayout.HasArchive(temp.FullName, "packs/sample.ccpmod"));
            Assert.Equal(Path.Combine("Resources", "sounds", "sample"),
                MacPackLayout.RelativePath(@"Resources\sounds/sample/"));
        }
        finally { temp.Delete(true); }
    }

    [Theory]
    [InlineData("/outside")]
    [InlineData(@"C:\other")]
    [InlineData(@"\\server\share")]
    [InlineData(@"packs\..\sample.ccpmod")]
    [InlineData("packs/../../outside")]
    [InlineData("packs//file")]
    public void AManifestCannotSelectAnAbsoluteOrParentPath(string path) =>
        Assert.Null(MacPackLayout.RelativePath(path));
}
