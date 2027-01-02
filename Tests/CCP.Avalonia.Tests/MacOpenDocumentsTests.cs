using System;
using System.IO;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class MacOpenDocumentsTests
{
    [Theory]
    [InlineData("ccp-mac-preview:panel", "panel")]
    [InlineData("ccp-mac-preview:launcher", "launcher")]
    [InlineData("ccp-mac-preview:panel?play", null)]
    [InlineData("ccp-mac-preview:panel#tab", null)]
    [InlineData("ccp-mac-preview://panel", null)]
    [InlineData("ccp-mac-preview:game", null)]
    [InlineData("ccp-mac-preview:mod", null)]
    [InlineData("ccp-mac-preview:%70anel", null)]
    [InlineData("ccp-mac-preview:--startup", null)]
    [InlineData("file:///tmp/one.ccpmod", null)]
    public void PreviewSchemeOnlyNamesTheTwoExistingSurfaces(string raw, string? expected) =>
        Assert.Equal(expected, MacOpenDocuments.Surface(new Uri(raw)));

    [Theory]
    [InlineData(true, true, true, true, false, false, true)]
    [InlineData(false, true, true, true, false, false, false)]
    [InlineData(true, false, true, true, false, false, false)]
    [InlineData(true, true, false, true, false, false, false)]
    [InlineData(true, true, true, false, false, false, false)]
    [InlineData(true, true, true, true, true, false, false)]
    [InlineData(true, true, true, true, false, true, false)]
    public void NavigationRequiresAnIdleReadyPanel(bool ready, bool enabled, bool welcomed,
        bool accepted, bool locked, bool busy, bool allowed) =>
        Assert.Equal(allowed, MacOpenDocuments.Eligible(ready, enabled, welcomed, accepted, locked, busy));

    [Theory]
    [InlineData(false, true, 0, false, true)]
    [InlineData(true, true, 0, false, false)]
    [InlineData(false, false, 0, false, false)]
    [InlineData(false, true, 1, false, false)]
    [InlineData(false, true, 0, true, false)]
    public void AGameModalOrActiveImportBlocksBothActivationKinds(
        bool game, bool launcherEnabled, int dialogs, bool importing, bool expected) =>
        Assert.Equal(expected, MacOpenDocuments.Free(game, launcherEnabled, dialogs, importing));

    [Fact]
    public void ALocalDocumentMustBeOneExistingModWithNoArguments()
    {
        var root = Directory.CreateTempSubdirectory("mac-open-");
        try
        {
            var path = Path.Combine(root.FullName, "local file.CCPMOD");
            var url = new Uri(path);
            Assert.Null(MacOpenDocuments.ModPath(url));
            File.WriteAllBytes(path, [1]);
            Assert.Equal(path, MacOpenDocuments.ModPath(url));
            Assert.Null(MacOpenDocuments.ModPath(new Uri(url.AbsoluteUri + "?query")));
            Assert.Null(MacOpenDocuments.ModPath(new Uri(url.AbsoluteUri + "#ref")));
            Assert.Null(MacOpenDocuments.ModPath(new Uri("file://remote.invalid/abc.ccpmod")));
            Assert.Null(MacOpenDocuments.ModPath(new Uri("ccp-mac-preview:panel")));
            File.Move(path, path + ".zip");
            Assert.Null(MacOpenDocuments.ModPath(new Uri(path + ".zip")));
        }
        finally { root.Delete(true); }
    }
}
