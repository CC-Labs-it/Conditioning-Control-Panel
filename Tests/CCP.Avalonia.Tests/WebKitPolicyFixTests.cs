using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Controls;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Linux WebKitGTK policy, popup, subframe isolation, resource-hook, and X11/GTK bounds resync fixes
/// for HypnoTube video pages and other hosted WebKit views.
/// </summary>
public sealed class WebKitPolicyFixTests
{
    private sealed class FakeAdapter
    {
        private IDisposable? _decidePolicySignal;
        public FakeAdapter(IDisposable? signal) => _decidePolicySignal = signal;
        public IDisposable? Peek() => _decidePolicySignal;
    }

    private sealed class FakeSignal : IDisposable
    {
        public bool Disposed;
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void DecidePolicy_NavigationAction_IgnoresOnlyWhenDenied()
    {
        var seen = new List<Uri?>();
        bool Allow(Uri? u) { seen.Add(u); return u?.Host == "hypnotube.com"; }

        Assert.Equal(WebKitPolicyFix.PolicyOutcome.Fallthrough,
            WebKitPolicyFix.EvaluatePolicyDecision(WebKitPolicyFix.PolicyDecisionNavigationAction,
                "https://hypnotube.com/video/bambi-bae-113979.html", Allow, _ => false));
        Assert.Equal(WebKitPolicyFix.PolicyOutcome.Ignore,
            WebKitPolicyFix.EvaluatePolicyDecision(WebKitPolicyFix.PolicyDecisionNavigationAction,
                "https://evil.example/redirect", Allow, _ => false));
        Assert.Equal(WebKitPolicyFix.PolicyOutcome.Ignore,
            WebKitPolicyFix.EvaluatePolicyDecision(WebKitPolicyFix.PolicyDecisionNavigationAction,
                null, Allow, _ => false));
        Assert.Equal(WebKitPolicyFix.PolicyOutcome.Fallthrough,
            WebKitPolicyFix.EvaluatePolicyDecision(WebKitPolicyFix.PolicyDecisionNavigationAction,
                null, _ => true, _ => false));
        Assert.Equal(3, seen.Count);
    }

    [Fact]
    public void DecidePolicy_NewWindowAction_IgnoresWhenHandledAndFallsThroughWhenUnhandled()
    {
        Uri? popup = null;
        var handledOutcome = WebKitPolicyFix.EvaluatePolicyDecision(
            WebKitPolicyFix.PolicyDecisionNewWindowAction,
            "https://hypnotube.com/video/next-123.html",
            _ => true,
            u => { popup = u; return true; });
        Assert.Equal(WebKitPolicyFix.PolicyOutcome.Ignore, handledOutcome);
        Assert.Equal("https://hypnotube.com/video/next-123.html", popup?.AbsoluteUri);

        var unhandledOutcome = WebKitPolicyFix.EvaluatePolicyDecision(
            WebKitPolicyFix.PolicyDecisionNewWindowAction,
            "https://hypnotube.com/video/next-123.html",
            _ => true,
            _ => false);
        Assert.Equal(WebKitPolicyFix.PolicyOutcome.Fallthrough, unhandledOutcome);
    }

    [Fact]
    public void DecidePolicy_ResponseDecision_IgnoresUnsupportedMimeOrAttachmentDownload_AndFallsThroughOtherwise()
    {
        bool navCalled = false, popupCalled = false;
        var supportedOutcome = WebKitPolicyFix.EvaluatePolicyDecision(
            WebKitPolicyFix.PolicyDecisionResponse,
            "https://media.hypnotube.com/videos/clip.mp4",
            _ => { navCalled = true; return false; },
            _ => { popupCalled = true; return true; },
            isResponseMimeSupported: true,
            isResponseDownload: false);
        Assert.Equal(WebKitPolicyFix.PolicyOutcome.Fallthrough, supportedOutcome);

        var unsupportedMimeOutcome = WebKitPolicyFix.EvaluatePolicyDecision(
            WebKitPolicyFix.PolicyDecisionResponse,
            "https://hypnotube.com/download/archive.zip",
            _ => { navCalled = true; return true; },
            _ => { popupCalled = true; return false; },
            isResponseMimeSupported: false,
            isResponseDownload: false);
        Assert.Equal(WebKitPolicyFix.PolicyOutcome.Ignore, unsupportedMimeOutcome);

        var attachmentDownloadOutcome = WebKitPolicyFix.EvaluatePolicyDecision(
            WebKitPolicyFix.PolicyDecisionResponse,
            "https://media.hypnotube.com/videos/clip.mp4",
            _ => { navCalled = true; return true; },
            _ => { popupCalled = true; return false; },
            isResponseMimeSupported: true,
            isResponseDownload: true);
        Assert.Equal(WebKitPolicyFix.PolicyOutcome.Ignore, attachmentDownloadOutcome);

        Assert.False(navCalled);
        Assert.False(popupCalled);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("inline", false)]
    [InlineData("inline; filename=\"clip.mp4\"", false)]
    [InlineData("attachment", true)]
    [InlineData("ATTACHMENT; filename=\"clip.mp4\"", true)]
    [InlineData("  attachment ; filename=\"clip.zip\"", true)]
    [InlineData("attachment-extra", false)]
    public void IsAttachmentContentDisposition_RecognizesAttachmentHeadersOnly(string? header, bool expected)
    {
        Assert.Equal(expected, WebKitPolicyFix.IsAttachmentContentDisposition(header));
    }

    [Fact]
    public void DecidePolicy_FailsClosed_WhenPolicyCheckThrowsOrDecisionTypeIsUnknown()
    {
        Assert.Equal(WebKitPolicyFix.PolicyOutcome.Ignore,
            WebKitPolicyFix.EvaluatePolicyDecision(
                WebKitPolicyFix.PolicyDecisionNavigationAction,
                "https://hypnotube.com/video/bambi-bae-113979.html",
                _ => throw new InvalidOperationException("boom"),
                _ => false));

        Assert.Equal(WebKitPolicyFix.PolicyOutcome.Ignore,
            WebKitPolicyFix.EvaluatePolicyDecision(
                WebKitPolicyFix.PolicyDecisionNewWindowAction,
                "https://hypnotube.com/video/bambi-bae-113979.html",
                _ => true,
                _ => throw new InvalidOperationException("boom")));

        Assert.Equal(WebKitPolicyFix.PolicyOutcome.Ignore,
            WebKitPolicyFix.EvaluatePolicyDecision(
                99,
                "https://hypnotube.com/video/bambi-bae-113979.html",
                _ => true,
                _ => false));
    }

    [Fact]
    public void ShippedGtkWebViewAdapter_ExposesDecidePolicySignalField_AndTakeClearsItOnce()
    {
        var gtkAdapterType = typeof(NativeWebView).Assembly.GetType("Avalonia.Controls.Gtk.GtkWebViewAdapter", throwOnError: true)!;
        var field = WebKitPolicyFix.FindDecidePolicySignalField(gtkAdapterType);
        Assert.NotNull(field);
        Assert.True(typeof(IDisposable).IsAssignableFrom(field!.FieldType));

        var sig = new FakeSignal();
        var fake = new FakeAdapter(sig);
        Assert.True(WebKitPolicyFix.TryTakeDecidePolicySignal(fake, out var taken));
        Assert.Same(sig, taken);
        Assert.Null(fake.Peek());
        Assert.False(WebKitPolicyFix.TryTakeDecidePolicySignal(fake, out var again));
        Assert.Null(again);
    }

    [Fact]
    public Task SubframePolicyCheck_DoesNotTriggerTopLevelLifecycleOrPoisonActiveNavigation() =>
        AvaloniaTestDispatcher.RunAsync(() =>
        {
            ChatThresholdLinksTests.Setup();
            var host = new WebHost { GateScrolller = false, BlockAds = true, RouteBrowserPopups = true };
            var gate = host.NewScrolllerEngine();
            gate(true);

            var videoPage = new Uri("http://127.0.0.1:18080/video/bambi-bae-113979.html");
            host.OnTopLevelNavigationStarted(videoPage);
            Assert.Equal(videoPage, host.ActiveNavigation);
            host.OnNavigationCompleted(videoPage);
            Assert.Null(host.ActiveNavigation);
            Assert.Equal(videoPage, host.CurrentUrl);

            int startingCount = 0, beginningCount = 0;
            host.NavigationStarting += () => startingCount++;
            host.NavigationBeginning += () => beginningCount++;

            // Subframe (e.g. JuicyAds iframe inside #playerOverlay on HypnoTube video pages): policy check runs,
            // but top-level lifecycle must stay untouched so fullscreen, audio sync, and Deeper survive.
            var adIframe = new Uri("http://127.0.0.1:18080/adshow.php?adzone=991248");
            Assert.True(host.CheckNavigationPolicy(adIframe));
            Assert.Equal(0, startingCount);
            Assert.Equal(0, beginningCount);
            Assert.Null(host.ActiveNavigation);

            // Real top-level click navigation still fires lifecycle and clears on FINISHED if aborted pre-commit.
            var nextVideo = new Uri("http://127.0.0.1:18080/video/next-video-99999.html");
            Assert.True(host.CheckNavigationPolicy(nextVideo));
            host.OnTopLevelNavigationStarted(nextVideo);
            Assert.Equal(1, startingCount);
            Assert.Equal(1, beginningCount);
            Assert.Equal(nextVideo, host.ActiveNavigation);

            host.OnTopLevelLoadFinished();
            Assert.Null(host.ActiveNavigation);
            return Task.CompletedTask;
        });

    [Fact]
    public Task CheckNavigationPolicy_EnforcesAllowNavigationForDeeperAndVrHosts() =>
        AvaloniaTestDispatcher.RunAsync(() =>
        {
            ChatThresholdLinksTests.Setup();
            var host = new WebHost { SuppressNewWindows = true };
            var gate = host.NewScrolllerEngine();
            gate(true);
            host.AllowNavigation = u => u.AbsolutePath.StartsWith("/video/", StringComparison.OrdinalIgnoreCase);

            Assert.True(host.CheckNavigationPolicy(new Uri("http://127.0.0.1:18080/video/bambi-bae-113979.html")));
            Assert.False(host.CheckNavigationPolicy(new Uri("http://127.0.0.1:18080/adshow.php?adzone=991248")));
            Assert.False(host.CheckNavigationPolicy(null));
            return Task.CompletedTask;
        });

    [Fact]
    public void LinuxWebResourceRequestedHook_OnlyAttachesWhenRequestHeaderIsSet()
    {
        // Linux Home browser / Deeper / VR: no RequestHeader -> skip synchronous GLib->UI resource round-trips.
        Assert.False(WebHost.NeedsWebResourceRequestedHook(isLinux: true, gateScrolller: false, hasRequestHeader: false));
        Assert.False(WebHost.NeedsWebResourceRequestedHook(isLinux: true, gateScrolller: true, hasRequestHeader: false));
        // Linux JustDrop with custom auth header -> must attach.
        Assert.True(WebHost.NeedsWebResourceRequestedHook(isLinux: true, gateScrolller: true, hasRequestHeader: true));
        // Windows keeps Scrolller request header rewriting when GateScrolller is true.
        Assert.True(WebHost.NeedsWebResourceRequestedHook(isLinux: false, gateScrolller: true, hasRequestHeader: false));
        Assert.False(WebHost.NeedsWebResourceRequestedHook(isLinux: false, gateScrolller: false, hasRequestHeader: false));
        Assert.True(WebHost.NeedsWebResourceRequestedHook(isLinux: false, gateScrolller: false, hasRequestHeader: true));
    }

    [Fact]
    public void LinuxBoundsResync_DividesHolderPixelsByGtkScaleFactor()
    {
        Assert.Equal((1200, 800), WebHost.GtkWindowSizeForHolder(1200, 800, 1));
        Assert.Equal((600, 400), WebHost.GtkWindowSizeForHolder(1200, 800, 2));
        Assert.Equal((601, 401), WebHost.GtkWindowSizeForHolder(1201, 801, 2));
        Assert.Equal((500, 300), WebHost.GtkWindowSizeForHolder(500, 300, 0));

        Assert.False(WebHost.NeedsLinuxResize(600, 400, 600, 400));
        Assert.True(WebHost.NeedsLinuxResize(500, 350, 1200, 800));
        Assert.False(WebHost.NeedsLinuxResize(500, 350, 0, 800));
    }

    [Fact]
    public void LinuxGtkResizeCoalescer_CoalescesRapidBurstToSingleIdleWithLatestSize()
    {
        var coalescer = new WebHost.GtkResizeCoalescer();
        var viewA = (IntPtr)0x1001;
        var viewB = (IntPtr)0x2002;

        // First request schedules a GLib idle callback; subsequent burst updates in place without re-enqueuing.
        var first = coalescer.EnqueueOrUpdate(viewA, 800, 600);
        Assert.NotNull(first);
        for (int i = 1; i <= 50; i++)
            Assert.Null(coalescer.EnqueueOrUpdate(viewA, 800 + i * 10, 600 + i * 5));

        // Independent view schedules its own idle callback without colliding.
        var other = coalescer.EnqueueOrUpdate(viewB, 1280, 720);
        Assert.NotNull(other);

        // Taking delivers the final coalesced dimensions and frees the slot for future resizes.
        Assert.Equal((1300, 850), coalescer.Take(viewA, first!));
        Assert.Equal((1280, 720), coalescer.Take(viewB, other!));

        // Cancel clears a failed enqueue so subsequent resizes can still schedule.
        var failed = coalescer.EnqueueOrUpdate(viewA, 900, 700);
        Assert.NotNull(failed);
        coalescer.Cancel(viewA, failed!);
        var retry = coalescer.EnqueueOrUpdate(viewA, 950, 750);
        Assert.NotNull(retry);
        Assert.Equal((950, 750), coalescer.Take(viewA, retry!));
    }

    [Fact]
    public Task PanicBlankNavigation_StaysSilentOnBothLinuxAndWindows() =>
        AvaloniaTestDispatcher.RunAsync(() =>
        {
            ChatThresholdLinksTests.Setup();
            var media = new Uri("http://127.0.0.1:5555/scrolller-media/images/a.mp4");
            var blank = new Uri("about:blank");
            var allowCalls = 0;
            var host = new WebHost { NativeViewFactory = () => new NativeWebView() };
            Assert.True(host.RecreateNativeView());
            host.Source = media;
            host.NewScrolllerEngine()(false); // also verifies failed gate does not show gate error during panic
            host.AllowNavigation = _ => { allowCalls++; return false; };

            int startingCount = 0, beginningCount = 0, completedCount = 0;
            host.NavigationStarting += () => startingCount++;
            host.NavigationBeginning += () => beginningCount++;
            host.NavigationCompleted += _ => completedCount++;

            WebHost.StopScrolllerForPanic();
            Assert.Null(host.Source);

            // Linux path (WebKitPolicyFix CheckNavigationPolicy + load-changed STARTED + NavigationCompleted).
            Assert.True(host.CheckNavigationPolicy(blank));
            Assert.False(host.CheckNavigationPolicy(media));
            host.OnTopLevelNavigationStarted(blank);
            host.OnNavigationCompleted(blank);

            // Windows path (NativeWebView NavigationStarted + NavigationCompleted).
            var blankArgs = new WebViewNavigationStartingEventArgs { Request = blank };
            host.OnNavigationStarted(null, blankArgs);
            Assert.False(blankArgs.Cancel);

            var redirectArgs = new WebViewNavigationStartingEventArgs { Request = media };
            host.OnNavigationStarted(null, redirectArgs);
            Assert.True(redirectArgs.Cancel);
            host.OnNavigationCompleted(media);

            Assert.Equal(0, allowCalls);
            Assert.Equal(0, startingCount);
            Assert.Equal(0, beginningCount);
            Assert.Equal(0, completedCount);
            Assert.Null(host.ActiveNavigation);
            Assert.Null(host.CurrentUrl);
            Assert.False(host.FindControl<Border>("Fallback")!.IsVisible);
            return Task.CompletedTask;
        });
}
