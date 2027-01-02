using System;
using System.IO;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class MacWebViewProfileTests
{
    [Fact]
    public void ReplacingTheHomeFolderCannotReuseThePreviousStore()
    {
        var root = Directory.CreateTempSubdirectory("ccp-webkit-");
        try
        {
            var home = Path.Combine(root.FullName, WebViewProfile.HomeFolderName);
            var prior = Path.Combine(root.FullName, "old");
            var first = WebViewProfile.AppleStoreId(home);
            Assert.NotEqual(Guid.Empty, first);
            Assert.Equal(first, WebViewProfile.AppleStoreId(home));
            Directory.Move(home, prior);
            var second = WebViewProfile.AppleStoreId(home);
            Assert.NotEqual(Guid.Empty, second);
            Assert.NotEqual(first, second);
            Assert.Equal(first, WebViewProfile.AppleStoreId(prior));
            File.WriteAllText(Path.Combine(home, "webkit-store.id"), "invalid");
            Assert.Equal(Guid.Empty, WebViewProfile.AppleStoreId(home));
        }
        finally { root.Delete(recursive: true); }
    }
}
