using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Deeper;
using ConditioningControlPanel.Services.Fyp.Online;
using ConditioningControlPanel.Services.Video.Browser;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF VideoService.cs:3207 and VideoService.Browser.cs:110,361: with the browser engine on, a
/// mandatory clip plays in the page player, LibVLC is the fallback, and panic closes the session.</summary>
public sealed class MandatoryVideoBrowserTests
{
    [Fact]
    public Task CreditedClipUsesVisibleBadgeAndPanicClosesIt() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var rig = new Rig();
        var o = MandatoryVideoOverlay.Instance;
        var lookup = o.CreditLookup;
        o.CreditLookup = _ => new ScrolllerCacheMeta("video", "test");
        o.RoutedPlaybackForTests = () => new FakePlayback();
        try
        {
            await rig.Open(strict: false);
            Assert.Null(o.Browser);
            Assert.False(BrowserVideoSurface.SessionActive);
            var button = Assert.Single(((Panel)o.Surfaces[0].Window.Content!).Children.OfType<Button>());
            Assert.True(button.IsVisible);
            PanicSurfaces.All.Single(s => s.Id == "engine").Stop(null);
            Assert.Empty(o.Windows);
        }
        finally { o.CreditLookup = lookup; o.RoutedPlaybackForTests = null; }
    });

    [Fact]
    public Task DecryptedPackClipIsServedWithRanges() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var rig = new Rig();
        var path = Path.Combine(CorePaths.MediaTemp(), "ccp_temp_0123456789abcdef0123456789abcdef.mp4");
        File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4 });
        try
        {
            var url = Assert.IsType<string>(BrowserVideoSurface.Map(path));
            Assert.Contains("ccp.packs/", url);
            using var client = new System.Net.Http.HttpClient();
            using var denied = await client.GetAsync(url.Split('?')[0]);
            Assert.Equal(System.Net.HttpStatusCode.Forbidden, denied.StatusCode);
            Assert.Null(WebAssetServer.Shared.ResolveFile("/ccp.packs/../settings.json"));
            using var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, url);
            request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(1, 2);
            using var response = await client.SendAsync(request);
            Assert.Equal(System.Net.HttpStatusCode.PartialContent, response.StatusCode);
            Assert.Equal(new byte[] { 2, 3 }, await response.Content.ReadAsByteArrayAsync());
        }
        finally { File.Delete(path); }
    });

    [Theory]
    [InlineData("https://example.com/a%20clip.mp4?x=1")]
    [InlineData("http://example.com/clip.webm")]
    public void RemoteClipPassesThroughToBrowser(string url)
    {
        Assert.Equal(new Uri(url).AbsoluteUri, BrowserVideoSurface.Map(url));
    }

    [Fact]
    public Task EligibleClipPlaysInTheBrowserAndPanicClosesIt() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var rig = new Rig();
        var o = MandatoryVideoOverlay.Instance;
        File.WriteAllText(Path.ChangeExtension(rig.Clip, ".funscript"), "{\"actions\":[{\"at\":0,\"pos\":0},{\"at\":1000,\"pos\":100}]}");
        var oldHaptics = ConditioningControlPanel.CoreHaptics.Service;
        using var haptics = new ConditioningControlPanel.Services.HapticService(new ConditioningControlPanel.Models.HapticSettings { FunScriptEnabled = true });
        ConditioningControlPanel.CoreHaptics.Service = haptics;
        try
        {
            await rig.Open(strict: false);
            var browser = Assert.IsType<MandatoryVideoOverlay.BrowserPlayback>(o.Browser);
            var page = browser.Views[0];
            Assert.Null(o.Sink);                                           // no LibVLC decoder
            Assert.Contains(page.View, o.Surfaces[0].Picture.Children);
            Assert.False(o.Surfaces[0].Video.IsVisible);
            Assert.True(BrowserVideoSurface.SessionActive);
            Assert.Equal(o.EffectivePlayerVolume / 100.0, page.Volume);
            Assert.Equal(1, rig.Ducks);

            page.View.OnNavigationCompleted(BrowserVideoSurface.Page);
            await Task.Delay(10);
            var times = new List<long>();
            using var sub = new Unsub(MandatoryVideoOverlay.SubscribePlaybackTime(times.Add));
            Send(page, new { type = "playing" });
            Send(page, new { type = "meta", durationMs = 2000 });
            Send(page, new { type = "time", ms = 1500 });
            Assert.True(o.FirstFrameMs >= 0);
            Assert.Equal(2000, browser.Length);
            Assert.Equal(new long[] { 1500 }, times);
            for (var i = 0; i < 100 && haptics.FunScript.LoadedScriptPath == null; i++) await Task.Delay(50);
            Assert.NotNull(haptics.FunScript.LoadedScriptPath);              // the Core hook runs the script on the page clock
            for (var i = 0; i < 5; i++) { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }
            var controls = Assert.Single(o.ControlHosts);                   // mute and close sit above the web view
            Assert.Same(o.Surfaces[0].Buttons.Row, controls.Content);
            Assert.True(controls.IsVisible && o.Surfaces[0].Buttons.Close.IsVisible);

            o.ToggleUserMute();                                             // the mute button reaches the page
            Assert.Equal(0, page.Volume);

            // The mute click activated the controls window: Esc pressed there still reaches the clip.
            controls.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Assert.True(o.GracePaused);
            Assert.False(page.View.IsVisible);                              // the grace card is not under the web view
            Assert.True(o.Surfaces[0].Grace.IsVisible);

            var windows = o.Windows.ToList();
            PanicSurfaces.All.Single(s => s.Id == "engine").Stop(null);
            Assert.Empty(o.Windows);
            Assert.All(windows, w => Assert.False(w.IsVisible));
            Assert.Null(o.Browser);
            Assert.Empty(o.ControlHosts);
            Assert.False(BrowserVideoSurface.SessionActive);
            Assert.Equal(rig.Ducks, rig.Unducks);
            Assert.Null(haptics.FunScript.LoadedScriptPath);
        }
        finally { haptics.FunScript.OnVideoStopped(); ConditioningControlPanel.CoreHaptics.Service = oldHaptics; }
    });

    /// <summary>WPF VideoService.cs:637-664 (#735) and VideoService.Browser.cs:585 (#874): a Deeper hold pauses
    /// through PausePrimary with the frame left on screen, its release never resumes under the grace card,
    /// and the page's own pause flag answers IsPlaying.</summary>
    [Fact]
    public Task EnhancementHoldPausesThePageAndCannotResumeUnderTheGraceCard() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var rig = new Rig();
        var o = MandatoryVideoOverlay.Instance;
        var e = new Enhancement { MediaType = MediaTypes.Video, Metadata = new EnhancementMetadata { Name = "test", Creator = "test" } };
        e.TimelineItems.Add(new TimelineItem { Kind = TimelineItemKind.Rule, Trigger = new TimeReachedTrigger { Time = 1 }, CooldownMs = 0,
            Action = new TriggerEffectAction { EffectType = EffectTypes.Flash, DurationMs = 500 } });
        File.WriteAllText(Path.ChangeExtension(rig.Clip, ".ccpenh.json"), EnhancementSerializer.Save(e));
        rig.Settings.Current.VideoEnhanceIfPossible = true;
        var (oldDispatcher, oldWebcam, oldPost) = (EnhancementHostService.DispatcherFactory, EnhancementHostService.WebcamProvider, CoreDispatch.PostProvider);
        var recorder = new SourceRecorder();
        try
        {
            EnhancementHostService.DispatcherFactory = () => recorder;
            EnhancementHostService.WebcamProvider = null;
            CoreDispatch.PostProvider = action => action();
            await rig.Open(strict: false);
            Assert.True(o.EnhancementRunning);
            var browser = o.Browser!;
            var page = browser.Views[0];
            page.View.OnNavigationCompleted(BrowserVideoSurface.Page);
            await Task.Delay(10);
            Send(page, new { type = "playing" });
            Send(page, new { type = "time", ms = 1500, playedMs = 1500, paused = false });
            var source = Assert.IsAssignableFrom<IPlaybackTimeSource>(recorder.Source);

            source.Pause();                                                  // a Deeper speak hold
            Assert.True(o.PrimaryPaused);
            Assert.False(browser.IsPlaying);
            Assert.True(page.View.IsVisible);                                // the paused frame stays on screen
            source.Play();
            Assert.False(o.PrimaryPaused);
            Assert.True(browser.IsPlaying);

            Send(page, new { type = "key", key = "Escape" });
            Dispatcher.UIThread.RunJobs();
            Assert.True(o.GracePaused);
            source.Pause();
            source.Play();                                                   // the hold released under the card
            Assert.True(o.GracePaused);
            Assert.False(browser.IsPlaying);
            Assert.False(page.View.IsVisible);
            o.ResumeFromGrace("test card resume");
            Assert.True(browser.IsPlaying && page.View.IsVisible && !o.PrimaryPaused);

            Send(page, new { type = "time", ms = 1600, playedMs = 1600, paused = true });   // a pause the page sits in
            Assert.False(browser.IsPlaying);
        }
        finally
        {
            (EnhancementHostService.DispatcherFactory, EnhancementHostService.WebcamProvider, CoreDispatch.PostProvider) = (oldDispatcher, oldWebcam, oldPost);
        }
    });

    /// <summary>WPF BrowserVideoEngine.cs:333-354, BrowserVideoSurface.cs:105-112: the video page runs on its own
    /// profile with autoplay, anti-MPO and anti-occlusion switches, and the shared chrome-off policy.</summary>
    [Fact]
    public Task SurfaceCarriesWindowsVideoSwitchesProfileAndChromePolicy() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var surface = new BrowserVideoSurface(_ => Task.FromResult<string?>("true"));
        var args = (WindowsWebView2EnvironmentRequestedEventArgs)System.Runtime.CompilerServices.RuntimeHelpers
            .GetUninitializedObject(typeof(WindowsWebView2EnvironmentRequestedEventArgs));
        surface.View.ApplyWindowsOptions(args);
        foreach (var flag in new[] { "--autoplay-policy=no-user-gesture-required", "--disable-direct-composition-video-overlays",
                     "--disable-features=CalculateNativeWinOcclusion", "--disable-backgrounding-occluded-windows" })
            Assert.Contains(flag, args.AdditionalBrowserArguments);
        Assert.Equal(Path.Combine(CorePaths.UserData, "browser_data_avalonia_video"), args.UserDataFolder);
        Assert.NotEqual(WebViewProfile.Folder, args.UserDataFolder);
        Assert.Equal((Action<IPlatformHandle?>)SpiralWebView2Policy.Attach, surface.View.ConfigureNative);
        surface.Dispose();
        return Task.CompletedTask;
    });

    /// <summary>WPF BrowserVideoEngine.cs:960-971 and player.js doPause/doResume: an Esc before the first frame
    /// holds the page paused with its start deadline stopped, so the clip neither plays under the card nor falls
    /// back; Resume plays it with a fresh deadline.</summary>
    [Fact]
    public Task EarlyGracePauseHoldsThePageWithoutFallback() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var rig = new Rig();
        var scripts = new List<string>();
        BrowserVideoSurface.Create = () => new BrowserVideoSurface(s => { scripts.Add(s); return Task.FromResult<string?>("true"); });
        var o = MandatoryVideoOverlay.Instance;
        await rig.Open(strict: false);
        var browser = o.Browser!;
        var page = browser.Views[0];
        Assert.True(page.StartupArmed);

        Assert.True(o.TryGracePause(false));                            // Esc before the page is even loaded
        Assert.False(page.StartupArmed);
        page.View.OnNavigationCompleted(BrowserVideoSurface.Page);
        await Task.Delay(10);
        Assert.Contains("\"paused\":true", scripts.Single(s => s.StartsWith("(function(c)")));   // the page starts paused
        Dispatcher.UIThread.RunJobs();
        Assert.Same(browser, o.Browser);
        Assert.False(BrowserVideoSurface.StoodDown);
        Assert.False(browser.IsPlaying);

        o.ResumeFromGrace("test card resume");
        Assert.Equal("window.ccpVideo?.resume();", scripts.Last());
        Assert.True(page.StartupArmed);                                 // a fresh start deadline
        Send(page, new { type = "playing" });
        Assert.True(browser.IsPlaying);
        Assert.False(page.StartupArmed);
    });

    /// <summary>WPF BrowserVideoEngine.cs:61-67,554-557 and VideoService.Browser.cs:179: strict rides the load
    /// script on every surface (mirrors included) so OS/Bluetooth media keys cannot pause the clip, while panic
    /// still stops every surface and releases the guard.</summary>
    [Fact]
    public Task StrictClipArmsMediaSessionGuardOnEverySurfaceAndPanicStopsIt() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var rig = new Rig();
        rig.TwoScreens();
        var perSurface = new List<List<string>>();
        BrowserVideoSurface.Create = () =>
        {
            var scripts = new List<string>();
            perSurface.Add(scripts);
            return new BrowserVideoSurface(s => { scripts.Add(s); return Task.FromResult<string?>("true"); });
        };
        var o = MandatoryVideoOverlay.Instance;
        await rig.Open(strict: true, windows: 2);
        var browser = o.Browser!;
        foreach (var page in browser.Views) page.View.OnNavigationCompleted(BrowserVideoSurface.Page);
        await Task.Delay(10);
        Assert.Equal(2, perSurface.Count);
        Assert.All(perSurface, scripts => Assert.Contains("\"strict\":true", scripts.Single(s => s.StartsWith("(function(c)"))));

        PanicSurfaces.All.Single(s => s.Id == "engine").Stop(null);
        Assert.Empty(o.Windows);
        Assert.Null(o.Browser);
        Assert.False(BrowserVideoSurface.SessionActive);
        Assert.All(perSurface, scripts => Assert.Contains("window.ccpVideo?.stop();", scripts));

        perSurface.Clear();
        await rig.Open(strict: false, windows: 2);
        foreach (var page in o.Browser!.Views) page.View.OnNavigationCompleted(BrowserVideoSurface.Page);
        await Task.Delay(10);
        Assert.All(perSurface, scripts => Assert.Contains("\"strict\":false", scripts.Single(s => s.StartsWith("(function(c)"))));
    });

    /// <summary>WPF VideoService.Browser.cs:166 and BrowserVideoEngine.cs:546: VideoBlurredBackgroundEnabled
    /// reaches every browser surface (primary and mirrors alike).</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task BlurredBackgroundSettingReachesEveryBrowserSurface(bool enabled) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var rig = new Rig();
        rig.TwoScreens();
        rig.Settings.Current.VideoBlurredBackgroundEnabled = enabled;
        var scripts = new List<string>();
        BrowserVideoSurface.Create = () => new BrowserVideoSurface(s => { scripts.Add(s); return Task.FromResult<string?>("true"); });
        await rig.Open(strict: false, windows: 2);
        foreach (var v in MandatoryVideoOverlay.Instance.Browser!.Views) v.View.OnNavigationCompleted(BrowserVideoSurface.Page);
        await Task.Delay(10);
        var loads = scripts.Where(s => s.StartsWith("(function(c)")).ToList();
        Assert.Equal(2, loads.Count);
        var expected = enabled ? "\"blurBackground\":true" : "\"blurBackground\":false";
        Assert.All(loads, s => Assert.Contains(expected, s));
    });

    [Fact]
    public Task ShortClipLoopAndFillConfigurePageExtendDeadlineAndStopCleanly() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var rig = new Rig();
        var other = Path.Combine(Path.GetDirectoryName(rig.Clip)!, "other.mp4");
        File.Copy(rig.Clip, other);
        var scripts = new List<string>();
        BrowserVideoSurface.Create = () => new BrowserVideoSurface(s => { scripts.Add(s); return Task.FromResult<string?>("true"); });
        var o = MandatoryVideoOverlay.Instance;
        rig.Video.DurationOf = _ => 20;
        (rig.Settings.Current.VideoMinDurationSeconds, rig.Settings.Current.MandatoryVideoLoopShortClips, rig.Settings.Current.MandatoryVideoFillShortWithOthers) = (60, true, false);
        await rig.Open(strict: false);
        var page = o.Browser!.Views[0];
        page.View.OnNavigationCompleted(BrowserVideoSurface.Page); await Task.Delay(10);
        Assert.Contains("\"loopUntilMs\":60000", scripts.Single(s => s.StartsWith("(function(c)")));
        Send(page, new { type = "playing" }); Send(page, new { type = "meta", durationMs = 20000 });
        Send(page, new { type = "meta", durationMs = 0 });
        Assert.Equal(20000, o.Browser.Length);
        Assert.False(o.SafetyDeadline.Expired(o.Time.GetUtcNow().UtcDateTime.AddSeconds(55)));
        Assert.True(o.SafetyDeadline.Expired(o.Time.GetUtcNow().UtcDateTime.AddSeconds(66)));
        rig.Video.Stop(); Send(page, new { type = "ended" }); Dispatcher.UIThread.RunJobs();
        Assert.True(o.Browser == null && o.Windows.Count == 0 && !BrowserVideoSurface.SessionActive && !rig.Video.IsPlaying);

        scripts.Clear();
        (rig.Settings.Current.MandatoryVideoLoopShortClips, rig.Settings.Current.MandatoryVideoFillShortWithOthers) = (false, true);
        var fillVideo = new MandatoryVideoScheduler(o, library: () => new[] { rig.Clip, other }) { DurationOf = _ => 20 };
        (o.Scheduler, CoreEngine.Video) = (fillVideo, fillVideo);
        try
        {
            Assert.True(fillVideo.Trigger(false));
            for (var i = 0; i < 100 && o.Windows.Count == 0; i++) await Task.Delay(50);
            var fillPage = o.Browser!.Views[0];
            fillPage.View.OnNavigationCompleted(BrowserVideoSurface.Page); await Task.Delay(10);
            var fillInit = scripts.Single(s => s.StartsWith("(function(c)"));
            Assert.Contains("\"loopUntilMs\":60000", fillInit); Assert.Contains("\"fillUrls\":[\"http://", fillInit);
            Send(fillPage, new { type = "meta", durationMs = 20000 });
            Assert.False(o.SafetyDeadline.Expired(o.Time.GetUtcNow().UtcDateTime.AddSeconds(55)));
        }
        finally { fillVideo.Stop(); }
    });

    private sealed class SourceRecorder : IActionDispatcher
    {
        internal IPlaybackTimeSource? Source;
        public Task DispatchAsync(EnhancementAction action, EnhancementDispatchContext ctx, System.Threading.CancellationToken ct = default)
        { Source = ctx.Source; return Task.CompletedTask; }
    }

    [Fact]
    // Parity correction: WPF routes attention clips to the browser (ShouldUseBrowser has no attention gate,
    // VideoService.Browser.cs:238 arms SetupAttention for the browser session) and draws the targets in the page.
    public Task AttentionChecksPlayInThePageAndScoreFromIt() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var rig = new Rig();
        var o = MandatoryVideoOverlay.Instance;
        var scripts = new List<string>();
        var nativeCreates = 0;
        BrowserVideoSurface.Create = () => new BrowserVideoSurface(s => { scripts.Add(s); return Task.FromResult<string?>("true"); });
        o.RoutedPlaybackForTests = () => { nativeCreates++; return new FakePlayback(); };
        try
        {
            (rig.Settings.Current.AttentionChecksEnabled, rig.Settings.Current.VideoGazeClickEnabled) = (true, true);
            await rig.Open(strict: false);
            Assert.True(o.AttentionArmed);
            Assert.Equal(0, nativeCreates);
            var page = Assert.IsType<MandatoryVideoOverlay.BrowserPlayback>(o.Browser).Views[0];

            o.Spawn(0);                                                     // before the page script ran: queued
            Assert.DoesNotContain(scripts, s => s.Contains("attentionShow"));
            page.View.OnNavigationCompleted(BrowserVideoSurface.Page);
            await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
            var show = Assert.Single(scripts, s => s.StartsWith("window.ccpVideo?.attentionShow?.("));
            Assert.Contains("\"reportMotion\":true", show);
            var target = Assert.Single(o.GazeTargets);
            Assert.Null(target.Root);                                       // nothing drawn under the web view

            Send(page, new { type = "playing" });
            Send(page, new { type = "attentionMove", id = target.Id, xPct = 0.25, yPct = 0.5, wPct = 0.1, hPct = 0.1 });
            Dispatcher.UIThread.RunJobs();
            Assert.True(target.GazeBounds is { Width: > 0, Height: > 0 });  // Focus Gaze sees the page target

            Assert.True(o.TryGracePause(false));                            // a click racing the pause takes no hit
            Send(page, new { type = "attentionClick", id = target.Id });
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, o.LiveTargets);
            o.ResumeFromGrace("test card resume");

            Send(page, new { type = "attentionClick", id = target.Id });
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, o.LiveTargets);
            Assert.Equal(1, o.Scheduler.AttentionHits);
            Assert.Contains(scripts, s => s.StartsWith("window.ccpVideo?.attentionHide?.(") && s.Contains("\"fade\":true"));

            PanicSurfaces.All.Single(s => s.Id == "engine").Stop(null);    // panic still ends an attention clip
            Assert.Empty(o.Windows);
            Assert.False(BrowserVideoSurface.SessionActive);
        }
        finally { o.RoutedPlaybackForTests = null; }
    });

    [Fact]
    public Task BrowserCreditUsesPlayedRanges() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var rig = new Rig();
        var o = MandatoryVideoOverlay.Instance;
        await rig.Open(strict: false);
        var page = o.Browser!.Views[0];
        page.View.OnNavigationCompleted(BrowserVideoSurface.Page);
        await Task.Delay(10);
        Send(page, new { type = "playing" });
        Send(page, new { type = "time", ms = 50000, playedMs = 2500, paused = false });
        Assert.Equal(2.5, o.CloseAll());
    });

    [Fact]
    public Task BrowserCapUsesPlayedTimeAndSeeksOnceOnMetadata() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var rig = new Rig();
        var o = MandatoryVideoOverlay.Instance;
        var scripts = new List<string>();
        BrowserVideoSurface.Create = () => new BrowserVideoSurface(s => { scripts.Add(s); return Task.FromResult<string?>("true"); });
        rig.Settings.Current.VideoMaxDurationSeconds = 10;
        rig.Settings.Current.VideoCutRandomStart = true;
        o.CutRandom = new Random(1);   // Random.Shared can pick offset 0 and skip the seek
        try
        {
        await rig.Open(strict: false);
        var page = o.Browser!.Views[0];
        page.View.OnNavigationCompleted(BrowserVideoSurface.Page);
        await Task.Delay(10);
        Send(page, new { type = "meta", durationMs = 60000 });
        Send(page, new { type = "meta", durationMs = 60000 });
        Assert.Single(scripts.Where(s => s.Contains("?.seek(")));
        Send(page, new { type = "playing" });
        Send(page, new { type = "time", ms = 50000, playedMs = 2000, paused = false });
        o.GuardTick();
        Assert.True(rig.Video.IsPlaying);
        Send(page, new { type = "time", ms = 58000, playedMs = 10000, paused = false });
        o.GuardTick();
        Dispatcher.UIThread.RunJobs();
        Assert.False(rig.Video.IsPlaying);
        }
        finally { o.CutRandom = Random.Shared; }
    });

    [Fact]
    public Task BrowserFallbackStartsAFreshCap() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var rig = new Rig();
        var o = MandatoryVideoOverlay.Instance;
        o.RoutedPlaybackForTests = () => new FakePlayback();
        rig.Settings.Current.VideoMaxDurationSeconds = 10;
        try
        {
            await rig.Open(strict: true);
            var page = o.Browser!.Views[0];
            page.View.OnNavigationCompleted(BrowserVideoSurface.Page);
            await Task.Delay(10);
            Send(page, new { type = "playing" });
            Send(page, new { type = "time", ms = 50000, playedMs = 8000, paused = false });
            Send(page, new { type = "error", code = 0 });
            Dispatcher.UIThread.RunJobs();
            Assert.Null(o.Browser);
            Assert.True(rig.Video.IsPlaying);
            o.FirstFrameMs = 0;
            o.FrameTs = System.Diagnostics.Stopwatch.GetTimestamp();
            o.PlayedSkew = 2;
            o.GuardTick();
            Dispatcher.UIThread.RunJobs();
            Assert.True(rig.Video.IsPlaying);
            o.PlayedSkew = 11;
            o.GuardTick();
            Dispatcher.UIThread.RunJobs();
            Assert.False(rig.Video.IsPlaying);
        }
        finally { o.RoutedPlaybackForTests = null; }
    });

    [Fact]
    public Task StopWinsOverQueuedBrowserFallback() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var rig = new Rig();
        var o = MandatoryVideoOverlay.Instance;
        var nativeStarts = 0;
        o.RoutedPlaybackForTests = () => { nativeStarts++; return new FakePlayback(); };
        try
        {
            await rig.Open(strict: false);
            var page = o.Browser!.Views[0];
            page.View.OnNavigationCompleted(BrowserVideoSurface.Page);
            await Task.Delay(10);
            Send(page, new { type = "error", code = 4 });
            rig.Video.Stop();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, nativeStarts);
            Assert.Equal(rig.Ducks, rig.Unducks);
            Assert.Empty(o.Windows);
        }
        finally { o.RoutedPlaybackForTests = null; }
    });

    [Fact]
    public Task BrowserFallbackKeepsDuckUntilStop() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var rig = new Rig();
        var o = MandatoryVideoOverlay.Instance;
        o.RoutedPlaybackForTests = () => new FakePlayback();
        try
        {
            await rig.Open(strict: false);
            var page = o.Browser!.Views[0];
            page.View.OnNavigationCompleted(BrowserVideoSurface.Page);
            await Task.Delay(10);
            Send(page, new { type = "error", code = 4 });
            Dispatcher.UIThread.RunJobs();
            Assert.Null(o.Browser);
            Assert.True(rig.Video.IsPlaying);
            Assert.Equal(1, rig.Ducks);
            Assert.Equal(0, rig.Unducks);
            rig.Video.Stop();
            Assert.Equal(1, rig.Unducks);
        }
        finally { o.RoutedPlaybackForTests = null; }
    });

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]   // a process crash after playing still hands the monitor back (WPF :921-931)
    [InlineData(true, true, true)]
    public Task FailedBrowserMirrorUncoversOnlyNonStrictPlayback(bool strict, bool mirrorStarted, bool processCrash) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var rig = new Rig();
        rig.TwoScreens();
        var pagesCreated = 0;
        BrowserVideoSurface.Create = () =>
        {
            var primaryPage = pagesCreated++ == 0;
            return new BrowserVideoSurface(_ => Task.FromResult<string?>(primaryPage || mirrorStarted ? "true" : "false"));
        };
        var o = MandatoryVideoOverlay.Instance;
        await rig.Open(strict, windows: 2);
        var browser = o.Browser!;
        var primary = browser.Views[0];
        var mirror = browser.Views[1];
        var mirrorSurface = o.Surfaces[1];
        var mirrorClosed = false;
        mirrorSurface.Window.Closed += (_, _) => mirrorClosed = true;

        primary.View.OnNavigationCompleted(BrowserVideoSurface.Page);
        Send(primary, new { type = "playing" });
        for (var i = 0; i < 5; i++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
        Assert.Equal(2, o.ControlHosts.Count);
        Assert.Equal(!strict, mirrorSurface.Buttons.Close.IsVisible);

        mirror.View.OnNavigationCompleted(BrowserVideoSurface.Page);
        if (mirrorStarted)
        {
            Send(mirror, new { type = "playing" });
            if (processCrash) mirror.View.OnBrowserProcessFailed();
            else Send(mirror, new { type = "error", code = 0 });
        }
        Dispatcher.UIThread.RunJobs();

        var keepCover = strict || (mirrorStarted && !processCrash);
        Assert.Equal(keepCover, mirrorSurface.Window.IsVisible);
        Assert.Equal(keepCover, o.Windows.Contains(mirrorSurface.Window));
        Assert.Equal(!keepCover, mirrorClosed);
        Assert.DoesNotContain(mirror.View, mirrorSurface.Picture.Children);
        Assert.Equal(keepCover ? 2 : 1, o.ControlHosts.Count);
        Assert.Same(primary, Assert.Single(browser.Views));
        Assert.Same(browser, o.Browser);
        Assert.True(browser.IsPlaying && rig.Video.IsPlaying);

        rig.Video.Stop();
        Assert.True(mirrorClosed);
        Assert.Empty(o.Windows);
        Assert.Empty(o.ControlHosts);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ProcessFailuresShareTwoStrikesAcrossVideoFeatures(bool mandatoryFirst) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var rig = new Rig();
        rig.TwoScreens();
        async Task FailMandatory()
        {
            await rig.Open(strict: false, windows: 2);
            var views = MandatoryVideoOverlay.Instance.Browser!.Views;
            Assert.Equal(2, views.Count);
            views[1].View.OnBrowserProcessFailed(); // One shared process must not count a mirror.
            Assert.Equal(mandatoryFirst ? 0 : 1, BrowserVideoSurface.ProcessFailures);
            views[0].View.OnBrowserProcessFailed();
            rig.Video.Stop(); // Retire the posted fallback before starting the next feature.
            Dispatcher.UIThread.RunJobs();
        }
        void FailBubble()
        {
            BubbleCountWindow.ShowOnAllMonitors(rig.Clip, BubbleCountScheduler.Difficulty.Easy, true, _ => { });
            var primary = BubbleCountWindow.OpenWindows.Single(w => w.Browser != null && w.Browser.Volume > 0);
            primary.Browser!.View.OnBrowserProcessFailed();
            BubbleCountWindow.ForceCloseAll();
            Dispatcher.UIThread.RunJobs();
        }
        if (mandatoryFirst) await FailMandatory(); else FailBubble();
        Assert.Equal(1, BrowserVideoSurface.ProcessFailures);
        Assert.False(BrowserVideoSurface.StoodDown);
        Assert.False(BrowserUnsafeVideoCache.Contains(rig.Clip));
        if (mandatoryFirst) FailBubble(); else await FailMandatory();
        Assert.Equal(2, BrowserVideoSurface.ProcessFailures);
        Assert.True(BrowserVideoSurface.StoodDown);
        Assert.False(BrowserUnsafeVideoCache.Contains(rig.Clip));
    });

    /// <summary>WPF VideoService.Browser.cs:172,175,630 and BrowserVideoEngine.cs:552-553: Gentle Visuals
    /// clips stay on the browser engine, send rate and fadeMs to primary and mirrors, delay controls until
    /// the page fade completes, and keep the natural soft exit curtain.</summary>
    [Fact]
    public Task GentleVisualsClipsStayOnTheBrowserEngineAndDelayControlsUntilFadeCompletes() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var rig = new Rig();
        rig.TwoScreens();
        var scripts = new List<string>();
        BrowserVideoSurface.Create = () => new BrowserVideoSurface(s => { scripts.Add(s); return Task.FromResult<string?>("true"); });
        rig.Settings.Current.GentleVisuals = true;
        rig.Settings.Current.GentleFadeSeconds = 0.25;
        rig.Settings.Current.GentleSpeed = 0.5;
        var o = MandatoryVideoOverlay.Instance;
        var oldClickThrough = o.MakeGentleClickThrough;
        o.MakeGentleClickThrough = _ => true;
        try
        {
            await rig.Open(strict: false, windows: 2);
            var browser = Assert.IsType<MandatoryVideoOverlay.BrowserPlayback>(o.Browser);
            Assert.Null(o.Sink);
            Assert.Equal(2, browser.Views.Count);
            foreach (var x in o.Surfaces)
                Assert.DoesNotContain(((Panel)x.Window.Content!).Children.OfType<Border>(), b => ReferenceEquals(b.Background, global::Avalonia.Media.Brushes.Black));

            foreach (var v in browser.Views) v.View.OnNavigationCompleted(BrowserVideoSurface.Page);
            await Task.Delay(10);
            Assert.Equal(2, scripts.Count);
            // B33: the stored 0.25 s choice is handed out at the switch's 300 ms rise floor.
            Assert.All(scripts, s => { Assert.Contains("\"rate\":1", s); Assert.Contains("\"fadeMs\":300", s); });

            Send(browser.Views[0], new { type = "playing" });
            Assert.Empty(o.ControlHosts);                                   // controls wait for the page fade
            Assert.Equal(1.0, o.Surfaces[0].Picture.Opacity);

            for (var i = 0; i < 40 && o.ControlHosts.Count < 2; i++)
            {
                await Task.Delay(25);
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
            }
            Assert.Equal(2, o.ControlHosts.Count);
            Assert.All(o.ControlHosts, host => Assert.True(host.IsVisible));

            Send(browser.Views[0], new { type = "ended" });
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(o.Windows);
            Assert.Null(o.Browser);
            Assert.Equal(2, o.ExitCurtains.Count);
            o.CloseAll();
            Assert.Empty(o.ExitCurtains);
        }
        finally { o.CloseAll(); o.MakeGentleClickThrough = oldClickThrough; }
    });

    /// <summary>Safety: panic during the browser gentle fade cancels the queued controls reveal and closes
    /// immediately with no soft exit curtain.</summary>
    [Fact]
    public Task PanicDuringGentleBrowserFadeCancelsQueuedControlsAndDropsCurtains() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var rig = new Rig();
        rig.Settings.Current.GentleVisuals = true;
        rig.Settings.Current.GentleFadeSeconds = 0.25;
        var o = MandatoryVideoOverlay.Instance;
        var oldClickThrough = o.MakeGentleClickThrough;
        o.MakeGentleClickThrough = _ => true;
        try
        {
            await rig.Open(strict: false);
            var browser = Assert.IsType<MandatoryVideoOverlay.BrowserPlayback>(o.Browser);
            var page = browser.Views[0];
            page.View.OnNavigationCompleted(BrowserVideoSurface.Page);
            await Task.Delay(10);
            Send(page, new { type = "playing" });
            Assert.Empty(o.ControlHosts);

            PanicSurfaces.All.Single(s => s.Id == "engine").Stop(null);
            await Task.Delay(300);
            for (var i = 0; i < 5; i++) { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }

            Assert.Empty(o.Windows);
            Assert.Null(o.Browser);
            Assert.Empty(o.ControlHosts);
            Assert.Empty(o.ExitCurtains);
            Assert.False(BrowserVideoSurface.SessionActive);
        }
        finally { o.CloseAll(); o.MakeGentleClickThrough = oldClickThrough; }
    });

    [Theory]
    [InlineData(false, false, 4, true)]    // media error before playing: LibVLC replay, the file is marked
    [InlineData(false, false, 0, true)]    // session failure before playing: LibVLC replay, the engine stays for the next clip (WPF blameFile: false)
    [InlineData(true, false, 100, false)]  // mid-clip: the clip ends
    [InlineData(true, true, 0, true)]      // mid-clip under strict, not the file: the lock holds via LibVLC
    [InlineData(true, true, 4, false)]     // mid-clip under strict, a bad file: the clip ends
    public Task BrowserFailureFallsBackOrEnds(bool started, bool strict, int code, bool replays) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var rig = new Rig();
        try { _ = new LibVlcAudio("--aout=dummy"); }
        catch (Exception e) { Assert.Skip("libvlc not available: " + e.Message); }
        var o = MandatoryVideoOverlay.Instance;
        await rig.Open(strict);
        var page = o.Browser!.Views[0];
        page.View.OnNavigationCompleted(BrowserVideoSurface.Page);
        await Task.Delay(10);
        if (started) Send(page, new { type = "playing" });
        Send(page, new { type = "error", code });
        Dispatcher.UIThread.RunJobs();
        Assert.Null(o.Browser);
        Assert.False(BrowserVideoSurface.SessionActive);
        Assert.Equal(code is >= 1 and <= 4 or 100, BrowserUnsafeVideoCache.Contains(rig.Clip));
        // WPF BrowserVideoEngine.IsAvailable (:208): neither a page error nor a file-blaming one stands the engine down.
        Assert.False(BrowserVideoSurface.StoodDown);
        Assert.Equal(replays, o.Sink != null);                          // the same clip on LibVLC
        Assert.Equal(replays, o.Windows.Count == 1 && rig.Video.IsPlaying);
        if (replays)
        {
            Assert.Equal(1, rig.Ducks);
            Assert.Equal(0, rig.Unducks);
        }
        rig.Video.Stop();
        Assert.Equal(rig.Ducks, rig.Unducks);
        Assert.Empty(o.Windows);
    });

    /// <summary>y31: a player page that never loaded (the 20 s start deadline with no navigation) is the head's form of
    /// WPF's dead browser environment (BrowserVideoEngine.cs:206-208): the clip replays on LibVLC and the engine stands
    /// down for the rest of the run, the file is not blamed. A page that loaded and then failed leaves the engine up
    /// (BrowserFailureFallsBackOrEnds, code 0).</summary>
    [Fact]
    public Task APlayerPageThatNeverLoadedStandsTheEngineDown() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var rig = new Rig();
        try { _ = new LibVlcAudio("--aout=dummy"); }
        catch (Exception e) { Assert.Skip("libvlc not available: " + e.Message); }
        var o = MandatoryVideoOverlay.Instance;
        await rig.Open(strict: false);
        var page = o.Browser!.Views[0];
        Assert.False(page.PageLoaded);
        typeof(BrowserVideoSurface).GetMethod("Fail", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(page, new object[] { false });   // what the start deadline runs
        Dispatcher.UIThread.RunJobs();
        Assert.Null(o.Browser);
        Assert.True(BrowserVideoSurface.StoodDown);
        Assert.False(BrowserUnsafeVideoCache.Contains(rig.Clip));
        Assert.Equal(0, BrowserVideoSurface.ProcessFailures);
        Assert.True(o.Sink != null && rig.Video.IsPlaying);              // the same clip on LibVLC
        rig.Video.Stop();
        Assert.Empty(o.Windows);
    });

    /// <summary>A focused mirror page reports Esc and the panic key too (WPF TranslateDomKey, VideoService.Browser.cs:851-881):
    /// with no global panic listener they are the only way out. Strict force-stops on both; a normal clip pauses on
    /// Esc and stops on the panic key (PanicOverridesAll on).</summary>
    [Theory]
    [InlineData("Escape", "F12", true)]
    [InlineData(".", "OemPeriod", true)]
    [InlineData("Backspace", "Back", true)]
    [InlineData("/", "OemQuestion", true)]
    [InlineData("Escape", "F12", false)]
    [InlineData(",", "OemComma", false)]
    public Task MirrorPageKeysReachTheClipWithoutTheGlobalListener(string dom, string panicKey, bool strict) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var rig = new Rig();
        rig.TwoScreens();
        rig.Settings.Current.PanicKey = panicKey;
        MandatoryVideoOverlay.PanicListenerLive = () => false;
        var o = MandatoryVideoOverlay.Instance;
        await rig.Open(strict, windows: 2);
        var mirror = o.Browser!.Views[1];
        Assert.Contains(mirror.View, o.Surfaces[1].Picture.Children);
        mirror.View.OnNavigationCompleted(BrowserVideoSurface.Page);
        await Task.Delay(10);
        Send(o.Browser.Views[0], new { type = "playing" });
        Send(mirror, new { type = "key", key = dom });
        Dispatcher.UIThread.RunJobs();
        if (strict || dom != "Escape") Assert.Empty(o.Windows);
        else Assert.True(o.GracePaused && o.Windows.Count == 2);
    });

    /// <summary>#1980: with the panic key switched off by the user a strict clip ignores Esc and the panic key, as WPF.
    /// A listener that is broken or never registered still leaves both as the way out (#875), and a normal clip
    /// still answers Esc.</summary>
    [Theory]
    [InlineData("Escape", true, true, true)]
    [InlineData("F12", true, true, true)]
    [InlineData("Escape", true, false, false)]
    [InlineData("F12", true, false, false)]
    [InlineData("Escape", false, true, false)]
    public Task PanicSwitchedOffHoldsAStrictClipUnlessTheListenerIsBroken(string key, bool strict, bool listener, bool holds) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var rig = new Rig();
        rig.Settings.Current.PanicKeyEnabled = false;
        MandatoryVideoOverlay.PanicListenerLive = () => listener;
        var o = MandatoryVideoOverlay.Instance;
        await rig.Open(strict);
        var page = o.Browser!.Views[0];
        page.View.OnNavigationCompleted(BrowserVideoSurface.Page);
        await Task.Delay(10);
        Send(page, new { type = "playing" });
        Send(page, new { type = "key", key });
        Dispatcher.UIThread.RunJobs();
        if (holds) Assert.True(rig.Video.IsPlaying && o.Windows.Count == 1 && !o.GracePaused);
        else Assert.True(o.GracePaused || o.Windows.Count == 0);
    });

    /// <summary>WPF VideoService.cs:5409-5446: under Lockdown a strict clip swallows Esc (no grace, no stop) and
    /// fires the Escape tripwire once. Headless twin of the ffmpeg-gated overlay case, so CI covers the call site.</summary>
    [Fact]
    public Task LockdownKeepsAStrictClipPlayingOnEscapeAndTripsOnce() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var rig = new Rig();
        rig.Settings.Current.LockdownTripwiresEnabled = true;
        rig.Settings.Current.LockdownDisablePanicKey = true;
        var previous = ConditioningControlPanel.Services.LockdownService.Current;
        using var lockdown = new ConditioningControlPanel.Services.LockdownService();
        ConditioningControlPanel.Services.LockdownService.Current = lockdown;
        var attempts = 0;
        lockdown.EscapeAttempted += _ => attempts++;
        try
        {
            var o = MandatoryVideoOverlay.Instance;
            await rig.Open(strict: true);
            lockdown.Activate(TimeSpan.FromMinutes(10));
            var page = o.Browser!.Views[0];
            page.View.OnNavigationCompleted(BrowserVideoSurface.Page);
            await Task.Delay(10);
            Send(page, new { type = "playing" });
            Send(page, new { type = "key", key = "Escape" });
            Dispatcher.UIThread.RunJobs();
            Assert.Single(o.Windows);
            Assert.False(o.GracePaused);
            Assert.Equal(1, attempts);
        }
        finally
        {
            lockdown.Deactivate();
            ConditioningControlPanel.Services.LockdownService.Current = previous;
        }
    });

    [Fact]
    public void PageKeysMapToKeyNamesAndABrowserSessionIsNeverDucked() => AvaloniaTestDispatcher.Run(() =>
    {
        Assert.Equal(global::Avalonia.Input.Key.D7, MandatoryVideoOverlay.PageKey("7"));
        Assert.Equal(global::Avalonia.Input.Key.Space, MandatoryVideoOverlay.PageKey(" "));
        Assert.Equal(global::Avalonia.Input.Key.Escape, MandatoryVideoOverlay.PageKey("Escape"));
        Assert.Equal(global::Avalonia.Input.Key.Back, MandatoryVideoOverlay.PageKey("Backspace"));
        var oem = new Dictionary<string, Key>
        {
            [","] = Key.OemComma, ["."] = Key.OemPeriod, ["-"] = Key.OemMinus, ["="] = Key.OemPlus, [";"] = Key.OemSemicolon,
            ["'"] = Key.OemQuotes, ["["] = Key.OemOpenBrackets, ["]"] = Key.OemCloseBrackets, ["\\"] = Key.OemBackslash,
            ["/"] = Key.OemQuestion, ["`"] = Key.OemTilde,
        };
        foreach (var (dom, key) in oem) Assert.Equal(key, MandatoryVideoOverlay.PageKey(dom));
        Assert.Null(MandatoryVideoOverlay.PageKey(""));

        using var rig = new Rig();
        rig.Settings.Current.ExcludeBambiCloudFromDucking = false;
        var sets = new List<string>();
        var audio = new LibVlcAudio(args =>
        {
            if (args.StartsWith("-f json")) return
                "[{\"index\":3,\"volume\":{\"mono\":{\"value\":65536}},\"properties\":{\"application.process.id\":\"2\",\"application.process.binary\":\"WebKitWebProcess\"}},"
                + "{\"index\":4,\"volume\":{\"mono\":{\"value\":65536}},\"properties\":{\"application.process.id\":\"3\",\"application.process.binary\":\"spotify\"}}]";
            lock (sets) sets.Add(args);
            return "";
        });
        var owner = new object();
        try
        {
            Assert.True(BrowserVideoSurface.TryAcquire(owner, rig.Clip));
            audio.Duck(50);
            audio.Drain();
            Assert.Equal(new[] { "set-sink-input-volume 4 32768" }, sets);   // the page's own audio stays up

            // WPF AudioService.cs:1030-1031 on Windows: the WebView2 session is the clip's own sound.
            var vol = new Dictionary<int, float> { [10] = 1f, [30] = 1f };
            var win = WindowsDucker.ForApp(null, body => body(vol.Keys.Select(pid => new DuckSession(pid, () => vol[pid], v => vol[pid] = v)).ToList()),
                pid => pid == 30 ? "msedgewebview2" : "spotify");
            win.Duck(50);
            win.Drain();
            Assert.Equal((0.5f, 1f), (vol[10], vol[30]));
            win.Unduck(-1);
            win.Drain();
        }
        finally { audio.Shutdown(); BrowserVideoSurface.Release(owner); }
    });

    internal static void Send(BrowserVideoSurface page, object message)
    {
        var json = JsonSerializer.SerializeToElement(message);
        var body = new Dictionary<string, JsonElement> { ["session"] = JsonSerializer.SerializeToElement(page.SessionId) };
        foreach (var p in json.EnumerateObject()) body[p.Name] = p.Value;
        page.View.OnWebMessage(JsonSerializer.Serialize(body));
    }

    private sealed class FakePlayback : IMandatoryPlayback
    {
        public long Time { get; set; }
        public long Length => 60_000;
        public bool IsPlaying => true;
        public bool IsSeekable => true;
        public bool HasVideo => true;
        public void SetPause(bool paused) { }
        public void Stop() { }
        public void Dispose() { }
    }

    private sealed class Unsub(Action? off) : IDisposable { public void Dispose() => off?.Invoke(); }

    internal sealed class Rig : IDisposable
    {
        private readonly Func<string>? _assets = CorePaths.EffectiveAssetsProvider;
        private readonly Func<SettingsService?>? _settings = CoreSettings.ServiceProvider;
        private readonly Func<string, string?, bool>? _gate = BrowserVideoGate.EngineAccepts;
        private readonly Func<BrowserVideoSurface?> _create = BrowserVideoSurface.Create;
        private readonly bool _stoodDown = BrowserVideoSurface.StoodDown;
        private readonly int _processFailures = BrowserVideoSurface.ProcessFailures;
        private readonly (Action<int>?, Action<long>?) _duck = (CoreAudio.DuckProvider, CoreAudio.UnduckProvider);
        private readonly MandatoryVideoScheduler _scheduler = MandatoryVideoOverlay.Instance.Scheduler;
        private readonly Func<bool> _listener = MandatoryVideoOverlay.PanicListenerLive;
        private readonly MandatoryVideoScheduler? _engineVideo = CoreEngine.Video;
        // The singleton's grace dedup stamp outlives a clip (WPF VideoService.cs:367); a later stepped-clock test reads it.
        private static readonly System.Reflection.FieldInfo LastGrace = typeof(MandatoryVideoOverlay).GetField("_lastGraceUtc", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        private readonly object? _lastGrace = LastGrace.GetValue(MandatoryVideoOverlay.Instance);
        private readonly string _dir = Directory.CreateTempSubdirectory("ccp-mvideo-browser-").FullName;
        internal readonly SettingsService Settings = new();
        internal readonly MandatoryVideoScheduler Video;
        internal int Ducks, Unducks;
        internal string Clip => Path.Combine(_dir, "videos", "clip.mp4");

        internal Rig()
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia().WithInterFont()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            Directory.CreateDirectory(Path.GetDirectoryName(Clip)!);
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Assets", "bubblecount-2s.mp4"), Clip);
            CorePaths.EffectiveAssetsProvider = () => _dir;
            CoreSettings.ServiceProvider = () => Settings;
            var s = Settings.Current;
            (s.BrowserVideoEngineEnabled, s.AudioOutputDeviceId, s.DualMonitorEnabled, s.MasterVolume) = (true, "", false, 80);
            (s.AttentionChecksEnabled, s.MandatoryVideoFloating, s.GentleVisuals, s.AudioDuckingEnabled) = (false, false, false, true);
            (s.PanicKeyEnabled, s.PanicKey, s.VideoMaxDurationSeconds) = (true, "F12", 0);
            BrowserVideoSurface.StoodDown = false;
            BrowserVideoSurface.ProcessFailures = 0;
            BrowserVideoGate.EngineAccepts = (p, k) => !BrowserUnsafeVideoCache.Contains(p, k) && BrowserVideoSurface.Map(p) != null;
            BrowserVideoSurface.Create = () => new BrowserVideoSurface(_ => Task.FromResult<string?>("true"));
            (CoreAudio.DuckProvider, CoreAudio.UnduckProvider) = (_ => Ducks++, _ => Unducks++);
            MandatoryVideoOverlay.PanicListenerLive = () => true;
            Video = new MandatoryVideoScheduler(MandatoryVideoOverlay.Instance, library: () => new[] { Clip });
            MandatoryVideoOverlay.Instance.Scheduler = Video;
            CoreEngine.Video = Video;
        }

        internal async Task Open(bool strict, int windows = 1)
        {
            Assert.True(Video.Trigger(strict));
            var o = MandatoryVideoOverlay.Instance;
            for (var i = 0; i < 100 && o.Windows.Count == 0; i++) await Task.Delay(50);   // the 1.3 s pre-roll
            Assert.Equal(windows, o.Windows.Count);
        }

        private static readonly System.Reflection.FieldInfo Lifetime = typeof(Application).GetField("_applicationLifetime", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        private object? _lifetime;
        private Func<Visual, IReadOnlyList<Screen>>? _query;
        private bool _twoScreens;

        /// <summary>The clip fills two monitors: a host window to enumerate from and a fake topology.</summary>
        internal void TwoScreens()
        {
            (_twoScreens, _lifetime, _query) = (true, Lifetime.GetValue(Application.Current), ScreenList.QueryOverride);
            Lifetime.SetValue(Application.Current, new ClassicDesktopStyleApplicationLifetime { MainWindow = new Window(), ShutdownMode = ShutdownMode.OnExplicitShutdown });
            ScreenList.QueryOverride = _ => new[] { MakeScreen(new PixelRect(0, 0, 1920, 1080), true), MakeScreen(new PixelRect(1920, 0, 1920, 1080), false) };
            (Settings.Current.FillAllMonitorsWithVideo, Settings.Current.VideoTargetMonitor) = (true, ConditioningControlPanel.Services.UI.MonitorTarget.All);
        }

        // Same Avalonia 12.1 internals as LockCardMultiMonitorTests.MakeScreen.
        private static Screen MakeScreen(PixelRect bounds, bool primary)
        {
            var screen = (Screen)Activator.CreateInstance(typeof(PlatformScreen), new object[] { new PlatformHandle(new IntPtr(bounds.X + 1), "headless-test") })!;
            typeof(Screen).GetProperty(nameof(Screen.Scaling))!.SetValue(screen, 1.0);
            typeof(Screen).GetProperty(nameof(Screen.Bounds))!.SetValue(screen, bounds);
            typeof(Screen).GetProperty(nameof(Screen.WorkingArea))!.SetValue(screen, bounds);
            typeof(Screen).GetProperty(nameof(Screen.IsPrimary))!.SetValue(screen, primary);
            return screen;
        }

        public void Dispose()
        {
            Video.Stop();
            if (_twoScreens) { ScreenList.QueryOverride = _query; Lifetime.SetValue(Application.Current, _lifetime); }
            LastGrace.SetValue(MandatoryVideoOverlay.Instance, _lastGrace);
            MandatoryVideoOverlay.Instance.Scheduler = _scheduler;
            MandatoryVideoOverlay.PanicListenerLive = _listener;
            CoreEngine.Video = _engineVideo;
            (CoreAudio.DuckProvider, CoreAudio.UnduckProvider) = _duck;
            BrowserVideoSurface.StoodDown = _stoodDown;
            BrowserVideoSurface.ProcessFailures = _processFailures;
            (BrowserVideoSurface.Create, BrowserVideoGate.EngineAccepts, CorePaths.EffectiveAssetsProvider, CoreSettings.ServiceProvider) = (_create, _gate, _assets, _settings);
            try { Directory.Delete(_dir, true); } catch { }
        }
    }
}
