using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

public sealed class BrowserPopupTests
{
    private static Task Run(Action<SettingsTabView, WebHost> check) =>
        AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<AvApp>().UseSkia().WithInterFont()
                    .With(AppFonts.Options(systemEmoji: false))
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            var page = new SettingsTabView();
            check(page, page.FindControl<WebHost>("BrowserWebHost")!);
            return Task.CompletedTask;
        });

    [Fact]
    public Task PopupUsesTheExistingHostAndItsLivePartnerDocument() => Run((page, host) =>
    {
        Assert.True(host.RouteBrowserPopups);
        host.Source = new Uri("https://bambicloud.com/");
        host.OnNavigationCompleted(new Uri("https://hypnotube.com/watch"));
        host.DocumentUrlReader = () => "https://hypnotube.com/watch";
        var before = host.NavigationRequests;
        Assert.True(host.OnBrowserPopup(new Uri("https://doubleclick.net/ads/popup")));
        Assert.Equal(before + 1, host.NavigationRequests);
        Assert.Equal("https://doubleclick.net/ads/popup", host.Source!.AbsoluteUri);
    });

    [Fact]
    public Task AdPopupIsHandledWithoutChangingThePage() => Run((page, host) =>
    {
        host.Source = new Uri("https://hypnotube.com/");
        host.OnNavigationCompleted(new Uri("https://bambicloud.com/watch"));
        host.DocumentUrlReader = () => "https://bambicloud.com/watch";
        var before = host.NavigationRequests;
        Assert.True(host.OnBrowserPopup(new Uri("https://doubleclick.net/ads/popup")));
        Assert.Equal(before, host.NavigationRequests);
        Assert.Equal("https://hypnotube.com/", host.Source!.AbsoluteUri);
    });

    [Theory]
    [InlineData("https://hypnotube.com/watch", "https://bambicloud.com/loading", false)]
    [InlineData("https://bambicloud.com/watch", "https://hypnotube.com/loading", true)]
    public Task PopupUsesNativeDocumentBeforeNavigationCompletes(string completed, string current, bool allowed) => Run((page, host) =>
    {
        host.OnNavigationCompleted(new Uri(completed));
        host.Source = new Uri(completed); // Also stale after a page-initiated redirect.
        host.DocumentUrlReader = () => current;
        var before = host.NavigationRequests;
        Assert.True(host.OnBrowserPopup(new Uri("https://doubleclick.net/ads/popup")));
        Assert.Equal(before + (allowed ? 1 : 0), host.NavigationRequests);
        Assert.Equal(allowed ? "https://doubleclick.net/ads/popup" : completed, host.Source!.AbsoluteUri);
        Assert.Equal(completed, host.CurrentUrl!.AbsoluteUri); // No completion was reported.
    });

    [Fact]
    public Task OrdinaryPopupNavigatesInPlaceWhileOtherEmbedsDoNotOptIn() => Run((page, host) =>
    {
        Assert.True(host.OnBrowserPopup(new Uri("https://example.org/watch")));
        Assert.Equal("https://example.org/watch", host.Source!.AbsoluteUri);
        var other = new WebHost();
        Assert.False(other.OnBrowserPopup(new Uri("https://example.org/watch")));
        Assert.Null(other.Source);
        Assert.Equal(0, other.NavigationRequests);
    });

    [Theory]
    [InlineData("file:///etc/passwd")]
    [InlineData("ms-settings:privacy")]
    public Task NonWebPopupIsSwallowedWithoutNavigating(string target) => Run((page, host) =>
    {
        host.DocumentUrlReader = () => "https://example.org/";
        var before = host.NavigationRequests;
        Assert.True(host.OnBrowserPopup(new Uri(target)));
        Assert.Equal(before, host.NavigationRequests);
    });

    [Fact]
    public Task OnlyTheTopFrameTokenCarriesHostMessages() => Run((page, host) =>
    {
        host.TopFrameGateWithoutEngine = true;
        var scripts = new System.Collections.Generic.List<string>();
        host.ScriptInvoker = js => { scripts.Add(js); return Task.FromResult<string?>(null); };
        var got = new System.Collections.Generic.List<string>();
        host.WebMessage += got.Add;
        host.OnWebMessage("{\"type\":\"fsExit\"}");                       // an iframe's spoof before the first load completes
        if (!OperatingSystem.IsWindows()) Assert.Empty(got);
        got.Clear();
        host.OnNavigationCompleted(new Uri("https://example.org/watch"));
        if (OperatingSystem.IsWindows())
        {
            // WebView2 keeps its own per-frame channel, so the gate is off: no token, no wrapper, messages unchanged.
            Assert.Null(host.TopFrameToken);
            Assert.DoesNotContain(scripts, js => js.Contains("ccpTop"));
            var raw = new[] { "{\"type\":\"fsExit\"}", "{\"ccpTop\":\"stale\",\"m\":\"ccp_browser_fullscreen_off\"}" };
            foreach (var m in raw) host.OnWebMessage(m);
            Assert.Equal(raw, got);
            return;
        }
        var token = host.TopFrameToken!;
        Assert.Contains(scripts, js => js.Contains("'" + token + "'"));
        host.OnWebMessage("{\"type\":\"fsExit\"}");                       // an iframe's spoof
        host.OnWebMessage("{\"ccpTop\":\"stale\",\"m\":\"ccp_browser_fullscreen_off\"}");
        host.OnWebMessage("{\"type\":\"ccpMedia\",\"active\":true}");     // the frame rule's one exception
        host.OnWebMessage(System.Text.Json.JsonSerializer.Serialize(new { ccpTop = token, m = "{\"type\":\"fsExit\"}" }));
        // The engine can deliver the carrier as a JSON-quoted string (BrowserCard and BrowserMedia decode that shape).
        var quoted = System.Text.Json.JsonSerializer.Serialize(System.Text.Json.JsonSerializer.Serialize(new { ccpTop = token, m = "{\"type\":\"ccpZoom\"}" }));
        host.OnWebMessage(quoted);
        host.OnWebMessage(System.Text.Json.JsonSerializer.Serialize("{\"ccpTop\":\"stale\",\"m\":\"{}\"}"));
        host.OnWebMessage(System.Text.Json.JsonSerializer.Serialize("{\"type\":\"fsExit\"}"));
        var quotedMedia = System.Text.Json.JsonSerializer.Serialize("{\"type\":\"ccpMedia\",\"active\":false}");
        host.OnWebMessage(quotedMedia);
        Assert.Equal(new[] { "{\"type\":\"ccpMedia\",\"active\":true}", "{\"type\":\"fsExit\"}", "{\"type\":\"ccpZoom\"}", quotedMedia }, got);
        host.OnNavigationCompleted(new Uri("https://example.org/next"));
        Assert.NotEqual(token, host.TopFrameToken);
    });
}
