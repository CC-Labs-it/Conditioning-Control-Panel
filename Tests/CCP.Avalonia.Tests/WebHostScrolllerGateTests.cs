using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading.Tasks;
using Avalonia.Controls;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Services.Fyp.Online;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// WPF ScrolllerWebGate (main c45d58a65) on this head's one web seam: every hosted page's Scrolller
/// requests leave with the honest user-agent and our Referer; while the licence switch is off a
/// Scrolller page is never loaded (navigation cancelled, Navigate/Source refused). The in-app
/// browser (GateScrolller=False) is the user's own browsing and stays untouched, as in WPF.
/// </summary>
public sealed class WebHostScrolllerGateTests
{
    [Fact]
    public Task DocumentStartFinishesBeforeGateAndOldEngineCannotReleaseNewEngine() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var pending = new TaskCompletionSource();
        var web = new WebHost { WindowsDocumentStartScript = "test", DocumentStartInstaller = script =>
        {
            Assert.Equal("test", script);
            return pending.Task;
        }};
        web.NewScrolllerEngine();
        var first = web.PrepareScrolllerGate(1, true);
        Assert.Null(web.ScrolllerGate);
        web.NewScrolllerEngine();
        pending.SetResult();
        await first;
        Assert.Null(web.ScrolllerGate);
        await web.PrepareScrolllerGate(2, true);
        Assert.True(web.ScrolllerGate);
    });

    [Fact]
    public Task BrowserInstallsFrameReporterBeforeNavigation() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var page = new ConditioningControlPanel.Avalonia.Views.Tabs.SettingsTabView();
        var web = page.FindControl<WebHost>("BrowserWebHost")!;
        string? installed = null;
        web.AllFramesDocumentStartInstaller = script => { installed = script; return Task.FromResult(true); };
        web.NewScrolllerEngine();
        await web.PrepareScrolllerGate(1, true);
        Assert.Contains(ConditioningControlPanel.Avalonia.Views.Tabs.SettingsTabView.FrameMediaScript, installed);
        Assert.Contains(ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow.BrowserMediaReporterScript, installed);
        Assert.Contains("window.top.postMessage", installed);
        Assert.True(web.ScrolllerGate);
    });

    [Fact]
    public Task AllFrameScriptInstallsBeforeNavigationOncePerEngine() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var pending = new TaskCompletionSource<bool>();
        var installs = 0;
        var web = new WebHost { AllFramesDocumentStartScript = "wheel", AllFramesDocumentStartInstaller = script =>
        {
            Assert.Equal("wheel", script);
            installs++;
            return pending.Task;
        }};
        web.NewScrolllerEngine();
        var gate = web.PrepareScrolllerGate(1, true);
        Assert.Null(web.ScrolllerGate);
        Assert.Equal(1, installs);
        pending.SetResult(true);
        await gate;
        Assert.True(web.ScrolllerGate);
        await web.PrepareScrolllerGate(1, true);
        Assert.Equal(1, installs);
        web.NewScrolllerEngine();
        await web.PrepareScrolllerGate(2, true);
        Assert.Equal(2, installs);
    });

    [Fact]
    public Task FailedDocumentStartDoesNotLeaveNavigationHeld() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var web = new WebHost { WindowsDocumentStartScript = "test", DocumentStartInstaller = _ => Task.FromException(new InvalidOperationException()) };
        web.NewScrolllerEngine();
        await web.PrepareScrolllerGate(1, true);
        Assert.True(web.ScrolllerGate);
    });

    [Fact]
    public Task StalledDocumentStartDoesNotLeaveNavigationHeld() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var pending = new TaskCompletionSource();
        var web = new WebHost { WindowsDocumentStartScript = "test", DocumentStartInstaller = _ => pending.Task };
        web.NewScrolllerEngine();
        await web.PrepareScrolllerGate(1, true).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(web.ScrolllerGate);
    });

    [Fact]
    public Task OnlyAcceptedNavigationStartsAreTrackedAndTheyExpire() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var web = new WebHost();
        var local = new Uri("http://127.0.0.1:5555/page");
        web.NewScrolllerEngine()(true);
        web.AllowNavigation = _ => true;
        web.Source = local;
        var accepted = new WebViewNavigationStartingEventArgs { Request = local };
        web.OnNavigationStarted(null, accepted);
        Assert.False(accepted.Cancel);
        Assert.Equal(local, web.ActiveNavigation);
        web.Navigate(local); // an equal Source does not raise PropertyChanged
        Assert.Null(web.ActiveNavigation);
        web.OnNavigationStarted(null, new WebViewNavigationStartingEventArgs { Request = local });
        Assert.Equal(local, web.ActiveNavigation);
        web.AllowNavigation = _ => false;
        var refused = new WebViewNavigationStartingEventArgs { Request = local };
        web.OnNavigationStarted(null, refused);
        Assert.True(refused.Cancel);
        Assert.Null(web.ActiveNavigation);
        web.AllowNavigation = _ => true;
        web.OnNavigationStarted(null, new WebViewNavigationStartingEventArgs { Request = local });
        web.OnNavigationCompleted(local);
        Assert.Null(web.ActiveNavigation);
        web.OnNavigationStarted(null, new WebViewNavigationStartingEventArgs { Request = local });
        web.NewScrolllerEngine(); // native adapter was destroyed or recreated
        Assert.Null(web.ActiveNavigation);
        return Task.CompletedTask;
    });

    [Fact]
    public Task GateRefusal_KeepsTheExistingNavigationAndSource() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var web = new WebHost();
        var page = new Uri("http://127.0.0.1:5555/page");
        web.NewScrolllerEngine()(false);
        web.AllowNavigation = _ => true;
        web.NavigationInvoker = _ => true;
        web.Source = page;
        var start = new WebViewNavigationStartingEventArgs { Request = page };
        web.OnNavigationStarted(null, start);
        Assert.False(start.Cancel);
        Assert.False(web.Navigate(new Uri("https://example.test/")));
        Assert.Equal(page, web.Source);
        Assert.Equal(page, web.ActiveNavigation);
        web.OnNavigationCompleted(page);
        Assert.Equal(page, web.CurrentUrl);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task ProgrammaticNavigation_PreservesReplacedLoad(bool sameUrl, bool failureBeforeStart) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var web = new WebHost();
        var first = new Uri("http://127.0.0.1:5555/first");
        var second = sameUrl ? first : new Uri(first, "/second");
        web.NewScrolllerEngine()(true);
        web.AllowNavigation = _ => true;
        web.NavigationInvoker = _ => true;
        web.Source = first;
        void Start(Uri url)
        {
            var e = new WebViewNavigationStartingEventArgs { Request = url };
            web.OnNavigationStarted(null, e);
            Assert.False(e.Cancel);
        }
        var finished = new List<(Uri, bool)>();
        web.NavigationFinished += (url, ok) => finished.Add((url, ok));
        Start(first);
        Assert.True(web.Navigate(second));
        if (failureBeforeStart) web.OnNavigationCompleted(first, success: false);
        Start(second);
        if (!failureBeforeStart) web.OnNavigationCompleted(first, success: false);
        Assert.Equal(second, web.ActiveNavigation);
        Assert.Null(web.CurrentUrl);
        Assert.Empty(finished);
        web.OnNavigationCompleted(second);
        Assert.Null(web.ActiveNavigation);
        Assert.Equal(second, web.CurrentUrl);
        Assert.Equal((second, true), Assert.Single(finished));
        return Task.CompletedTask;
    });

    [Fact]
    public Task FailedProgrammaticNavigation_DoesNotMaskLaterFailure() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var web = new WebHost();
        var page = new Uri("http://127.0.0.1:5555/page");
        web.NewScrolllerEngine()(true);
        web.AllowNavigation = _ => true;
        web.NavigationInvoker = _ => false;
        web.OnNavigationStarted(null, new WebViewNavigationStartingEventArgs { Request = page });
        Assert.False(web.Navigate(page));
        web.OnNavigationStarted(null, new WebViewNavigationStartingEventArgs { Request = page });
        var finished = new List<bool>();
        web.NavigationFinished += (_, ok) => finished.Add(ok);
        web.OnNavigationCompleted(page, success: false);
        Assert.Null(web.ActiveNavigation);
        Assert.Equal(page, web.CurrentUrl);
        Assert.False(Assert.Single(finished));
        return Task.CompletedTask;
    });

    private static readonly Uri Page = new("https://scrolller.com/r/x");
    private static readonly Uri Media = new("https://images.scrolller.com/a/b.jpg");

    private static Task WithSwitch(bool enabled, Action body)
    {
        var (wasOn, wasCap) = (ScrolllerPolicy.Enabled, ScrolllerPolicy.MaxClipShortSide);
        ScrolllerPolicy.Apply(enabled, wasCap);
        return AvaloniaTestDispatcher.RunAsync(() =>
        {
            try { body(); }
            finally { ScrolllerPolicy.Apply(wasOn, wasCap); }
            return Task.CompletedTask;
        });
    }

    private static bool Cancelled(WebHost web, Uri target)
    {
        var e = new WebViewNavigationStartingEventArgs { Request = target };
        web.OnNavigationStarted(null, e);
        return e.Cancel;
    }

    [Fact]
    public Task SwitchOffNeverLoadsAScrolllerPage() => WithSwitch(false, () =>
    {
        var web = new WebHost();
        Assert.True(Cancelled(web, Page));
        Assert.Equal(1, web.ScrolllerRefusals);
        web.Navigate(Media);
        Assert.Equal(2, web.ScrolllerRefusals);
        Assert.Equal(1, web.RefusedNavigations);
        web.Navigate(new Uri("http://127.0.0.1:3001/"));          // not Scrolller: not this gate's refusal
        Assert.Equal(2, web.ScrolllerRefusals);
        Assert.False(web.GateScrolllerRequest(Media, _ => null, (_, _) => true));   // nothing to rewrite: never sent

        var browser = new WebHost { GateScrolller = false };     // the in-app browser
        Cancelled(browser, Page);
        Assert.Equal(0, browser.ScrolllerRefusals);
    });

    [Fact]
    public Task SwitchOnLetsScrolllerThrough() => WithSwitch(true, () =>
    {
        var web = new WebHost();
        Cancelled(web, Page);                                    // the test sandbox may still cancel it
        Assert.Equal(0, web.ScrolllerRefusals);
    });

    [Fact]
    public Task ScrolllerRequestsLeaveWithTheHonestUserAgent() => WithSwitch(true, () =>
    {
        var web = new WebHost();
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["User-Agent"] = "Mozilla/5.0 Edg/155", ["Referer"] = "https://reddit.com/r/x",
        };
        bool Set(string n, string v) { headers[n] = v; return true; }
        string? Get(string n) => headers.TryGetValue(n, out var v) ? v : null;

        Assert.True(web.GateScrolllerRequest(Media, Get, Set));
        Assert.Equal(ScrolllerSource.HonestUserAgent, headers["User-Agent"]);
        Assert.Equal("https://cclabs.app/", headers["Referer"]);
        Assert.Equal(1, web.ScrolllerRewrites);

        headers["Referer"] = "https://ccp.game/index.html";     // our own page's referer is kept
        Assert.True(web.GateScrolllerRequest(Media, Get, Set));
        Assert.Equal("https://ccp.game/index.html", headers["Referer"]);

        headers["User-Agent"] = "edge";
        Assert.False(web.GateScrolllerRequest(new Uri("https://notscrolller.com/a.jpg"), Get, Set));
        Assert.False(new WebHost { GateScrolller = false }.GateScrolllerRequest(Media, Get, Set));
        Assert.Equal("edge", headers["User-Agent"]);
    });

    [Theory]
    [InlineData("https://images.scrolller.com/a/b.jpg", false)]
    [InlineData("https://scrolller.com/a.jpg", false)]
    [InlineData("http://127.0.0.1:5555/scrolller-media/~token/images/a.jpg", false)]
    [InlineData("https://images.scrolller.com/a/b.mp4", true)]
    public Task PanicClearsMediaIncludingRedirectsAndHeldPages(string url, bool redirect) => WithSwitch(true, () =>
    {
        var media = new Uri(url);
        var web = new WebHost();
        var report = web.NewScrolllerEngine();
        if (redirect)
        {
            web.Source = new Uri("http://127.0.0.1:5555/preview.html");
            web.OnNavigationCompleted(media);
            Assert.Equal(media, web.CurrentUrl);
        }
        else web.Source = media;
        Assert.NotNull(web.Source); // fail-proof: it really names a page before panic
        var browser = new WebHost { GateScrolller = false, Source = media };
        var other = new WebHost { Source = new Uri("http://127.0.0.1:5555/other.html") };
        var stop = System.Linq.Enumerable.Single(
            ConditioningControlPanel.Avalonia.Views.Windows.PanicSurfaces.All, s => s.Id == "scrolller-web").Stop;
        stop(null);
        Assert.Null(web.Source);
        Assert.Null(web.CurrentUrl);
        report(true); // a late gate report cannot restore the held source
        Assert.Null(web.Source);
        Assert.Equal(media, browser.Source);
        Assert.NotNull(other.Source);
        Assert.True(ScrolllerPolicy.Enabled);
        stop(null); // idle/idempotent
        web.Navigate(media); // panic does not disable subsequent explicit use
        Assert.Equal(media, web.Source);
        stop(null);
        Assert.Null(web.Source);
        web.Source = null;
        browser.Source = null;
        other.Source = null;
    });

    [Fact]
    public Task PanicClearsAnUncompletedMediaNavigation() => WithSwitch(true, () =>
    {
        var web = new WebHost { Source = new Uri("http://127.0.0.1:5555/preview.html") };
        var media = new Uri("http://127.0.0.1:5555/scrolller-media/images/a.mp4");
        var navigation = new WebViewNavigationStartingEventArgs { Request = media };
        web.OnNavigationStarted(null, navigation);
        Assert.False(navigation.Cancel);
        Assert.Null(web.CurrentUrl); // the redirect has not completed yet
        Assert.NotNull(web.Source);
        System.Linq.Enumerable.Single(ConditioningControlPanel.Avalonia.Views.Windows.PanicSurfaces.All,
            s => s.Id == "scrolller-web").Stop(null);
        Assert.Null(web.Source);
    });

    /// <summary>The engine's own header collection, as the GTK/WebView2 adapters hand it over.</summary>
    private sealed class Headers : WebViewWebRequestHeaders
    {
        public readonly Dictionary<string, string> D = new(StringComparer.OrdinalIgnoreCase);
        public override int Count => D.Count;
        public override IEnumerable<string> Keys => D.Keys;
        public override IEnumerable<string> Values => D.Values;
        public override bool TrySet(string name, string value) { D[name] = value; return true; }
        public override bool TryRemove(string name) => D.Remove(name);
        public override bool ContainsKey(string key) => D.ContainsKey(key);
        public override bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out string value) => D.TryGetValue(key, out value);
        public override IEnumerator<KeyValuePair<string, string>> GetEnumerator() => D.GetEnumerator();
    }

    [Fact]
    public Task TheEngineHandlerRewritesTheRequestItIsHanded() => WithSwitch(true, () =>
    {
        var web = new WebHost();
        var h = new Headers();
        (h.D["User-Agent"], h.D["Referer"]) = ("Mozilla/5.0 Edg/155", "https://reddit.com/r/x");
        web.StampRequestHeader(new WebResourceRequestedEventArgs
        {
            Request = new WebViewWebResourceRequest { Uri = Media, Method = HttpMethod.Get, Headers = h },
        });
        Assert.Equal(ScrolllerSource.HonestUserAgent, h.D["User-Agent"]);
        Assert.Equal("https://cclabs.app/", h.D["Referer"]);
        Assert.Equal(1, web.ScrolllerRewrites);
    });
}
