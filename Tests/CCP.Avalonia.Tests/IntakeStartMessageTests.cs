using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Skia;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Newtonsoft.Json.Linq;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>ccp-bugs #1866, Graded Intake stuck on "Opening Graded Intake..." on Windows. The page leaves that screen
/// only when the host's <c>init</c> reaches web-shim.js, so these tests follow the frame past
/// <see cref="IntakeHostWindow.Posted"/>: the script the host runs is given to the page's own shim in node.</summary>
public sealed class IntakeStartMessageTests
{
    private static readonly Uri Page = new("http://127.0.0.1:5173/intake/index.html");

    private static void EnsureApp()
    {
        if (Application.Current is null)
            AppBuilder.Configure<AvApp>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    /// <summary>An intake host with its engine replaced by a list of the scripts it was asked to run.</summary>
    private static (IntakeHostWindow Host, List<string> Scripts, List<string?> Posted) NewHost()
    {
        EnsureApp();
        var host = new IntakeHostWindow { PageUrl = Page };
        var scripts = new List<string>();
        var posted = new List<string?>();
        host.Web.ScriptInvoker = s => { scripts.Add(s); return Task.FromResult<string?>(null); };
        host.Posted += json => posted.Add((string?)JObject.Parse(json)["type"]);
        return (host, scripts, posted);
    }

    // PageContract imports the shim once without a host. The shim picks its carrier while it loads, so it is
    // imported again (the query makes it a new module) after the engine's own globals are in place.
    private const string Hear =
        "async (_, a) => {"
        + " if (a.engine === 'webview2') globalThis.chrome = { webview: Object.assign(new EventTarget(), { postMessage() {} }) };"
        + " else globalThis.invokeCSharpAction = () => {};"
        + " const shim = await import(a.shim + '?engine=' + a.engine);"
        + " let heard = null; shim.on('init', m => { heard = m; });"
        + " for (const s of a.scripts) (0, eval)(s);"
        + " return { hosted: shim.isHosted, heard }; }";

    [Theory]
    [InlineData("webview2")]    // Windows: chrome.webview exists, so the shim never installs __ccpRnPush
    [InlineData("webkitgtk")]   // Linux: only invokeCSharpAction, so the shim installs __ccpRnPush
    public async Task InitReachesThePagesShimOnBothEngines(string engine)
    {
        var sent = new List<string>();
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            var (host, scripts, _) = NewHost();
            try { host.HandleMessage("{\"type\":\"ready\"}"); sent.AddRange(scripts); }
            finally { host.Close(); }
            return Task.CompletedTask;
        });
        var shim = new Uri(Path.Combine(ConditioningControlPanel.Tests.SourceRoots.RepoRoot, "Assets", "web", "intake", "web-shim.js")).AbsoluteUri;

        var result = PageContract.Run("intake/index.html", "intake/web-shim.js", Hear,
            new JObject { ["engine"] = engine, ["shim"] = shim, ["scripts"] = new JArray(sent) });

        Assert.True((bool)result["hosted"]!);
        Assert.Equal("init", (string?)result["heard"]?.SelectToken("type"));
        Assert.Equal(1, (int?)result["heard"]!["protocol"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task AReadySentWhileThePageLoadsIsAnsweredOnlyIfThatLoadSucceeds(bool success) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var (host, _, posted) = NewHost();
        try
        {
            host.Web.RecordAllowedNavigation(Page);
            host.Web.OnWebMessage("{\"type\":\"ready\",\"protocol\":1}");
            Assert.Empty(posted);

            host.Web.OnNavigationCompleted(Page, success);
            Assert.Equal(success ? new[] { "init", "fullscreen" } : Array.Empty<string>(), posted);
        }
        finally { host.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task OnlyReadyForThisPageIsHeld() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var (host, _, posted) = NewHost();
        try
        {
            // Any other early frame is dropped, as before.
            host.Web.RecordAllowedNavigation(Page);
            host.Web.OnWebMessage("{\"type\":\"fullscreen-set\",\"on\":true}");
            host.Web.OnNavigationCompleted(Page);
            Assert.Empty(posted);
            Assert.NotEqual(WindowState.FullScreen, host.WindowState);
        }
        finally { host.Close(); }

        (host, _, posted) = NewHost();
        try
        {
            // A ready sent while some other document loads is not this page's.
            host.Web.RecordAllowedNavigation(new Uri("http://127.0.0.1:5173/dtrh/index.html"));
            host.Web.OnWebMessage("{\"type\":\"ready\",\"protocol\":1}");
            host.Web.OnNavigationCompleted(Page);
            Assert.Empty(posted);
        }
        finally { host.Close(); }
        return Task.CompletedTask;
    });
}
