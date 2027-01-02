using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Games;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class MacGameWebViewTests
{
    [Theory]
    [InlineData(-1001, "Timeout")]
    [InlineData(-1003, "HostNameNotResolved")]
    [InlineData(-1006, "HostNameNotResolved")]
    [InlineData(-1004, "CannotConnect")]
    [InlineData(-1005, "ConnectionAborted")]
    [InlineData(-1009, "Disconnected")]
    [InlineData(-999, null)]
    [InlineData(0, null)]
    public void NavigationErrorsUseOnlyKnownEngineNames(int code, string? name)
    {
        Assert.Equal(name, MacWebProcessWatch.KnownFailure("NSURLErrorDomain", code));
        Assert.Null(MacWebProcessWatch.KnownFailure("WKErrorDomain", code));
        Assert.Null(MacWebProcessWatch.KnownFailure(null, code));
    }

    [Fact]
    public Task AppleErrorsFollowTheAcceptedCompletionOnce() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        ChatThresholdLinksTests.Setup();
        var host = new WebHost { NavigationInvoker = _ => true };
        var first = new Uri("http://127.0.0.1:1234/first");
        var second = new Uri("http://127.0.0.1:1234/second");
        var order = new List<string>();
        host.NavigationErrorNamed += order.Add;
        host.NavigationFinished += (_, success) => order.Add(success ? "loaded" : "failed");
        host.RecordAllowedNavigation(first);
        Assert.True(host.Navigate(second));
        host.RecordAllowedNavigation(second);
        host.StageMacError("Timeout");
        host.OnNavigationCompleted(first, false);
        Assert.Empty(order);
        Assert.Null(host.LastNavigationError);
        host.OnNavigationCompleted(second, false);
        Assert.Equal(new[] { "failed" }, order);
        host.StageMacError("Disconnected");
        host.OnNavigationCompleted(second, true);
        Assert.Null(host.LastNavigationError);
        host.StageMacError("CannotConnect");
        host.OnNavigationCompleted(second, false);
        Assert.Equal("CannotConnect", host.LastNavigationError);
        Assert.Equal(new[] { "failed", "loaded", "CannotConnect", "failed" }, order);
        return Task.CompletedTask;
    });

    [Fact]
    public Task LocalGameSetupRespectsTheSeparateStoresAndLeavesOtherPagesAlone() =>
        AvaloniaTestDispatcher.RunAsync(() =>
        {
            ChatThresholdLinksTests.Setup();
            foreach (var (id, folder) in new[]
            {
                ("loom", "browser_data_loom"),
                (GameWindow.PbpId, "browser_data_piecebypiece_avalonia")
            })
            {
                var host = new WebHost();
                MacGameWebView.Prepare(host, id, new Uri("http://127.0.0.1:1234/index.html"));
                Assert.True(host.MacLocalGame);
                Assert.Equal(Path.Combine(CorePaths.UserData, folder), host.PersistentUserDataFolder);
            }

            var existing = new WebHost { PersistentUserDataFolder = "caller-owned" };
            MacGameWebView.Prepare(existing, "loom", new Uri("http://127.0.0.1:1234/"));
            Assert.Equal("caller-owned", existing.PersistentUserDataFolder);
            foreach (var location in new[] { "about:blank", "https://127.0.0.1:1234/", "relative" })
            {
                var host = new WebHost();
                MacGameWebView.Prepare(host, "loom", new Uri(location, UriKind.RelativeOrAbsolute));
                Assert.False(host.MacLocalGame);
                Assert.Null(host.PersistentUserDataFolder);
            }
            return Task.CompletedTask;
        });

    [Fact]
    public Task LocalRaceKeepsItsOwnFolderAndInstallsOnlyOncePerEngine() =>
        AvaloniaTestDispatcher.RunAsync(() =>
        {
            ChatThresholdLinksTests.Setup();
            var host = new WebHost { InjectCarrier = true, HostedPageMotion = true, WindowsUserDataFolder = "race" };
            MacGameWebView.Prepare(host, GameWindow.GlassroadId, new Uri("http://127.0.0.1:1234/glassroad/index.html"));
            Assert.True(host.MacLocalGame);
            Assert.Null(host.PersistentUserDataFolder);
            Assert.Equal("race", host.WindowsUserDataFolder);

            var scripts = new List<string>();
            host.NativeCarrierInvoker = host.MotionScriptInstaller = script =>
            {
                scripts.Add(script);
                return Task.FromResult(true);
            };
            var report = host.NewScrolllerEngine();
            report(false);
            report(false);
            Assert.Equal(WebHost.CarrierShim, scripts[0]);
            if (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux())
            {
                Assert.Equal(2, scripts.Count);
                Assert.Contains("prefers-reduced-motion", scripts[1]);
                Assert.DoesNotContain("__REDUCE__", scripts[1]);
            }
            else Assert.Single(scripts);
            Assert.False(host.ScrolllerGate);
            return Task.CompletedTask;
        });

    [Fact]
    public async Task ConcurrentReadersSeeOneStoreAndDifferentProfilesDoNotShareIt()
    {
        var root = Directory.CreateTempSubdirectory("ccp-webkit-games-");
        try
        {
            var game = Path.Combine(root.FullName, "game");
            var ids = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => WebViewProfile.AppleStoreId(game))));
            var id = Assert.Single(ids.Distinct());
            Assert.NotEqual(Guid.Empty, id);
            Assert.NotEqual(id, WebViewProfile.AppleStoreId(Path.Combine(root.FullName, WebViewProfile.HomeFolderName)));
            Assert.Single(Directory.GetFiles(game));
        }
        finally { root.Delete(recursive: true); }
    }
}
