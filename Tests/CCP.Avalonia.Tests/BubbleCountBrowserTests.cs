using System;
using System.IO;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;
using ConditioningControlPanel.Services.Video.Browser;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using Xunit;
namespace CCP.Avalonia.Tests;
public sealed class BubbleCountBrowserTests {
    [Fact]
    public Task Browser_gate_rejects_competing_owner_unmapped_file_and_missing_provider() => AvaloniaTestDispatcher.RunAsync(() => {
        EnsureApp();
        using var game = new BrowserGame();
        Assert.True(BubbleCountHost.Instance.CanPlayPath(game.Clip));
        var owner = new object();
        Assert.True(BrowserVideoSurface.TryAcquire(owner, game.Clip));
        var competing = new object();
        Assert.False(BrowserVideoSurface.TryAcquire(competing, game.Clip));
        BrowserVideoSurface.Release(competing);
        Assert.True(BrowserVideoSurface.SessionActive);
        BrowserVideoSurface.Release(owner);
        Assert.False(BrowserVideoSurface.SessionActive);
        Assert.Null(BrowserVideoSurface.Map(Path.Combine(Path.GetTempPath(), "outside.mp4")));
        game.Settings.Current.AudioOutputDeviceId = "headphones";
        Assert.False(BrowserVideoSurface.TryAcquire(owner, game.Clip));
        game.Settings.Current.AudioOutputDeviceId = "";
        BrowserVideoSurface.Seed(); // headless never offers a native browser, even if packages exist
        Assert.False(BrowserVideoGate.ShouldUseBrowser(game.Clip));
        return Task.CompletedTask;
    });
    [Fact]
    public Task BrowserDurationCorrectionReachesTheHostCallback() => AvaloniaTestDispatcher.RunAsync(() => {
        EnsureApp();
        using var game = new BrowserGame();
        var durations = new List<double>();
        BubbleCountHost.Instance.Show(game.Clip, 0, true, _ => { }, () => { }, durations.Add);
        var browser = Assert.Single(BubbleCountWindow.OpenWindows).Browser!;
        browser.View.OnNavigationCompleted(BrowserVideoSurface.Page);
        Send(browser, "meta", durationMs: 600000);
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(600, Assert.Single(durations));
        BubbleCountWindow.ForceCloseAll();
        Send(browser, "meta", durationMs: 700000);
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Single(durations);
        return Task.CompletedTask;
    });

    [Fact]
    public Task ReplacingOrClosingGameKeepsRemixGateBusyUntilBrowserStops() => AvaloniaTestDispatcher.RunAsync(() => {
        EnsureApp();
        using var game = new BrowserGame();
        var oldVideo = CoreEngine.Video;
        var oldBusy = ConditioningControlPanel.Avalonia.Views.Tabs.SettingsTabView.RemixBrowserMediaBusy;
        var observed = new System.Collections.Generic.List<bool>();
        try {
            CoreEngine.Video = null;
            ConditioningControlPanel.Avalonia.Views.Tabs.SettingsTabView.RemixBrowserMediaBusy = false;
            Assert.False(ConditioningControlPanel.Avalonia.Views.Overlays.FlashOverlay.RemixVideoBusy());
            BrowserVideoSurface.Create = () => new BrowserVideoSurface(script => {
                if (script.Contains("?.stop()")) observed.Add(ConditioningControlPanel.Avalonia.Views.Overlays.FlashOverlay.RemixVideoBusy());
                return Task.FromResult<string?>("true");
            });
            BubbleCountWindow.ShowOnAllMonitors(game.Clip, BubbleCountScheduler.Difficulty.Easy, false, _ => { });
            Assert.Single(BubbleCountWindow.OpenWindows);
            BubbleCountWindow.ShowOnAllMonitors(game.Clip, BubbleCountScheduler.Difficulty.Easy, false, _ => { });
            Assert.Contains(true, observed); // orphan disposal happens before publishing idle
            observed.Clear();
            Assert.Single(BubbleCountWindow.OpenWindows).Close();
            Assert.Contains(true, observed); // the closing player's stop still holds the gate
            Assert.False(ConditioningControlPanel.Avalonia.Views.Overlays.FlashOverlay.RemixVideoBusy());
        }
        finally {
            BubbleCountWindow.ForceCloseAll();
            CoreEngine.Video = oldVideo;
            ConditioningControlPanel.Avalonia.Views.Tabs.SettingsTabView.RemixBrowserMediaBusy = oldBusy;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task PanicForceCloseUnloadsTheBrowserDecoder() => AvaloniaTestDispatcher.RunAsync(() => {
        EnsureApp();
        using var game = new BrowserGame();
        var scripts = new List<string>();
        BrowserVideoSurface.Create = () => new BrowserVideoSurface(s => { scripts.Add(s); return Task.FromResult<string?>("true"); });
        BubbleCountWindow.ShowOnAllMonitors(game.Clip, BubbleCountScheduler.Difficulty.Easy, false, _ => { });
        Assert.Single(BubbleCountWindow.OpenWindows);
        BubbleCountWindow.ForceCloseAll();
        // WPF BubbleCountWindow.xaml.cs:1156-1158: the page drops src and load()s, not just a pause.
        Assert.Contains("window.ccpVideo?.stop();", scripts);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Poisoned_native_still_allows_browser_and_skips_failed_browser_fallback() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        using var game = new BrowserGame();
        var saved = BubbleCountWindow.NativeUnavailable;
        try
        {
            BubbleCountWindow.NativeUnavailable = true;
            Assert.True(BubbleCountHost.Instance.CanPlayPath(game.Clip));
            BubbleCountWindow.ShowOnAllMonitors(game.Clip, BubbleCountScheduler.Difficulty.Easy, true,
                _ => game.Completed++, () => game.Skipped++);
            Assert.NotNull(Assert.Single(BubbleCountWindow.OpenWindows).Browser);
            BubbleCountWindow.ForceCloseAll();
            BrowserVideoSurface.Create = () => null;
            BubbleCountWindow.ShowOnAllMonitors(game.Clip, BubbleCountScheduler.Difficulty.Easy, true,
                _ => game.Completed++, () => game.Skipped++);
            Assert.Equal(1, game.Skipped);
            Assert.Equal(0, game.Completed);
            Assert.Empty(BubbleCountWindow.OpenWindows);
            Assert.False(BrowserVideoSurface.SessionActive);
        }
        finally { BubbleCountWindow.NativeUnavailable = saved; }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData("ended")]
    [InlineData("error")]
    public Task PlayedTerminalOpensOneAnswerAndLateCallbacksDoNothing(string terminal) => AvaloniaTestDispatcher.RunAsync(() => {
        EnsureApp();
        using var game = new BrowserGame();
        BubbleCountWindow.ShowOnAllMonitors(game.Clip, BubbleCountScheduler.Difficulty.Easy, true, _ => game.Completed++);
        var w = Assert.Single(BubbleCountWindow.OpenWindows);
        var browser = w.Browser!;
        browser.View.OnNavigationCompleted(BrowserVideoSurface.Page);
        Assert.Equal(0.75, browser.Volume);
        // Bubbles wait for the picture, the safety time starts over with it, and a repeated "playing" keeps both timers.
        object? Timer(string name) => typeof(BubbleCountWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w);
        var opening = Timer("_safetyTimer");
        Assert.Null(Timer("_bubbleSpawnTimer"));
        Send(browser, "playing");
        var (spawn, safety) = (Timer("_bubbleSpawnTimer"), Timer("_safetyTimer"));
        Assert.NotNull(spawn);
        Assert.NotSame(opening, safety);
        Send(browser, "playing");
        Assert.Same(spawn, Timer("_bubbleSpawnTimer"));
        Assert.Same(safety, Timer("_safetyTimer"));
        Send(browser, terminal); Send(browser, terminal);
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Single(BubbleCountResultWindow.OpenWindows);
        BubbleCountWindow.ForceCloseAll(); BubbleCountResultWindow.ForceCloseAll();
        Send(browser, "playing"); Send(browser, "ended");
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.False(BrowserVideoSurface.SessionActive);
        Assert.Empty(BubbleCountResultWindow.OpenWindows);
        Assert.Equal(0, game.Completed);
        return Task.CompletedTask;
    });
    [Theory]
    [InlineData("ended", 23.0, 23.0)]
    [InlineData("escape", 12.0, 12.0)]
    [InlineData("panic", 17.0, 17.0)]
    public Task BrowserPlaybackCreditsOnceThroughTerminalPaths(string terminal, double elapsed, double expected) => AvaloniaTestDispatcher.RunAsync(() => {
        EnsureApp();
        using var game = new BrowserGame();
        BubbleCountWindow.ShowOnAllMonitors(game.Clip, BubbleCountScheduler.Difficulty.Easy, false, _ => game.Completed++);
        var w = Assert.Single(BubbleCountWindow.OpenWindows);
        var browser = w.Browser!;
        double now = 100;
        var credits = new List<double>();
        w.WatchNow = () => now;
        w.WatchCredit = credits.Add;
        browser.View.OnNavigationCompleted(BrowserVideoSurface.Page);
        Send(browser, "meta", durationMs: 30000);
        Send(browser, "playing");
        now += elapsed;
        if (terminal == "ended") Send(browser, "ended");
        else if (terminal == "escape")
            browser.View.OnWebMessage(JsonSerializer.Serialize(new { session = browser.SessionId, type = "key", key = "Escape" }));
        else BubbleCountWindow.ForceCloseAll();
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(expected, Assert.Single(credits), 3);
        if (terminal == "ended") Assert.Single(BubbleCountResultWindow.OpenWindows);
        else Assert.Empty(BubbleCountWindow.OpenWindows);
        BubbleCountWindow.ForceCloseAll();
        BubbleCountResultWindow.ForceCloseAll();
        Send(browser, "ended");
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(expected, Assert.Single(credits), 3);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task PlayerStallCreditsFurthestPositionOnEndOrSafetyTimeout(bool safetyTimeout) => AvaloniaTestDispatcher.RunAsync(async () => {
        EnsureApp();
        using var game = new BrowserGame();
        BubbleCountWindow.ShowOnAllMonitors(game.Clip, BubbleCountScheduler.Difficulty.Easy, false, _ => game.Completed++);
        var w = Assert.Single(BubbleCountWindow.OpenWindows);
        var browser = w.Browser!;
        double now = 100;
        var credits = new List<double>();
        w.WatchNow = () => now;
        w.WatchCredit = credits.Add;
        browser.View.OnNavigationCompleted(BrowserVideoSurface.Page);
        Send(browser, "meta", durationMs: 60000);
        var events = new FakePlaybackEvents();
        w.BindPlaybackEvents(events, () => true);
        events.Start(); events.Position(4); events.Position(8); events.Position(7);
        now += 50;
        if (safetyTimeout) {
            // Use the LibVLC branch of the real safety-timer callback and shorten only its delay.
            typeof(BubbleCountWindow).GetField("_useBrowser", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(w, false);
            typeof(BubbleCountWindow).GetMethod("StartSafetyTimer", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, new object[] { -4.99 });
            for (var i = 0; i < 100 && credits.Count == 0; i++) await Task.Delay(10);
        }
        else { events.End(); events.End(); }
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(8, Assert.Single(credits), 3);
        Assert.Single(BubbleCountResultWindow.OpenWindows);
        BubbleCountWindow.ForceCloseAll(); BubbleCountResultWindow.ForceCloseAll();
        events.End(); global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(8, Assert.Single(credits), 3);
    });

    private sealed class FakePlaybackEvents : IBubbleCountPlaybackEvents {
        public event Action? Playing;
        public event Action<double>? TimeChanged;
        public event Action? Ended;
        internal void Start() => Playing?.Invoke();
        internal void Position(double seconds) => TimeChanged?.Invoke(seconds);
        internal void End() => Ended?.Invoke();
    }

    [Fact]
    public Task BrowserGameRestoresSharedFailureState() => AvaloniaTestDispatcher.RunAsync(() => {
        EnsureApp();
        var (stoodDown, failures) = (BrowserVideoSurface.StoodDown, BrowserVideoSurface.ProcessFailures);
        try {
            BrowserVideoSurface.StoodDown = true;
            BrowserVideoSurface.ProcessFailures = 7;
            using (var game = new BrowserGame()) {
                Assert.False(BrowserVideoSurface.StoodDown);
                Assert.Equal(0, BrowserVideoSurface.ProcessFailures);
                BrowserVideoSurface.StoodDown = true;
                BrowserVideoSurface.ProcessFailures = 2;
            }
            Assert.True(BrowserVideoSurface.StoodDown);
            Assert.Equal(7, BrowserVideoSurface.ProcessFailures);
        }
        finally { (BrowserVideoSurface.StoodDown, BrowserVideoSurface.ProcessFailures) = (stoodDown, failures); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task PanicStopsPendingBrowserFailure() => AvaloniaTestDispatcher.RunAsync(() => {
        EnsureApp();
        using var game = new BrowserGame();
        var old = CoreEngine.BubbleCount;
        var previous = BrowserVideoSurface.ProcessFailures;
        try {
            CoreEngine.BubbleCount = new BubbleCountScheduler(BubbleCountHost.Instance);
            BubbleCountWindow.ShowOnAllMonitors(game.Clip, BubbleCountScheduler.Difficulty.Easy, true, _ => game.Completed++);
            var browser = Assert.Single(BubbleCountWindow.OpenWindows).Browser!;
            browser.View.OnNavigationCompleted(BrowserVideoSurface.Page);
            Send(browser, "playing");
            browser.View.OnBrowserProcessFailed();
            foreach (var surface in PanicSurfaces.All)
                if (surface.Id == "engine") surface.Stop(null!);
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Empty(BubbleCountWindow.OpenWindows);
            Assert.Empty(BubbleCountResultWindow.OpenWindows);
            Assert.Equal(0, game.Completed);
        }
        finally { CoreEngine.BubbleCount = old; BrowserVideoSurface.ProcessFailures = previous; }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task BrowserProcessFailureEndsPrimaryAndCountsOnce(bool played) => AvaloniaTestDispatcher.RunAsync(() => {
        EnsureApp();
        using var game = new BrowserGame();
        var previous = BrowserVideoSurface.ProcessFailures;
        BrowserVideoSurface.ProcessFailures = 0;
        try {
            for (var round = 0; round < 2; round++) {
                BubbleCountWindow.ShowOnAllMonitors(game.Clip, BubbleCountScheduler.Difficulty.Easy, true, _ => game.Completed++);
                var primary = Assert.Single(BubbleCountWindow.OpenWindows);
                var browser = primary.Browser!;
                browser.View.OnNavigationCompleted(BrowserVideoSurface.Page);
                if (played) Send(browser, "playing");
                browser.View.OnBrowserProcessFailed();
                browser.View.OnBrowserProcessFailed();
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.Equal(round + 1, BrowserVideoSurface.ProcessFailures);
                Assert.Equal(round == 1, BrowserVideoSurface.StoodDown);
                Assert.False(BrowserUnsafeVideoCache.Contains(game.Clip));
                Assert.Equal(played ? 1 : 0, BubbleCountResultWindow.OpenWindows.Count);
                BubbleCountWindow.ForceCloseAll(); BubbleCountResultWindow.ForceCloseAll();
            }
        }
        finally { BrowserVideoSurface.ProcessFailures = previous; }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(1, true)]
    [InlineData(4, true)]
    [InlineData(100, true)]
    [InlineData(101, true)]
    [InlineData(102, false)]
    [InlineData(103, false)]
    [InlineData(0, false)]
    [InlineData(-1, false)] // mirror construction failure
    [InlineData(-2, false)] // mirror startup timeout
    [InlineData(-3, false)] // mirror process failure
    public Task Browser_only_primary_media_failures_make_the_file_unsafe(int code, bool unsafeFile) => AvaloniaTestDispatcher.RunAsync(() => {
        EnsureApp();
        using var game = new BrowserGame();
        using var noVlc = new SharedVlc(null); // the LibVLC replay of an unsafe file cannot start either: a skip, never a loss
        BubbleCountWindow.ShowOnAllMonitors(game.Clip, BubbleCountScheduler.Difficulty.Easy, true,
            ok => { Assert.False(ok); game.Completed++; }, () => game.Skipped++);
        var primary = Assert.Single(BubbleCountWindow.OpenWindows);
        var (browser, create) = (primary.Browser!, BrowserVideoSurface.Create);
        browser.View.OnNavigationCompleted(BrowserVideoSurface.Page);
        var secondary = new BubbleCountWindow(game.Clip, BubbleCountScheduler.Difficulty.Easy, true,
            _ => game.Completed++, isPrimary: false);
        typeof(BubbleCountWindow).GetField("_useBrowser", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(secondary, true);
        BrowserVideoSurface.Create = code == -1 ? () => null : create;
        secondary.Show();
        BrowserVideoSurface.Create = create;
        if (code != -1) {
            secondary.Browser!.View.OnNavigationCompleted(BrowserVideoSurface.Page);
            Assert.Equal(0, secondary.Browser!.Volume);
            if (code == -2) typeof(BrowserVideoSurface).GetMethod("Fail", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(secondary.Browser, new object[] { false });
            else if (code == -3) secondary.Browser.View.OnBrowserProcessFailed();
            else Send(secondary.Browser, "error", code: code);
        }
        else Assert.Null(secondary.Browser);
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.False(BrowserUnsafeVideoCache.Contains(game.Clip));
        Assert.True(primary.IsVisible);
        Assert.False(BrowserVideoSurface.StoodDown);
        BrowserVideoSurface.Release(primary);
        Assert.True(BrowserVideoSurface.TryAcquire(primary, game.Clip));
        Send(browser, "error", code: code);
        Send(browser, "playing"); Send(browser, "ended");
        Send(browser, "error", code: 4); // first failure wins before dispatcher drain
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(unsafeFile, BrowserUnsafeVideoCache.Contains(game.Clip));
        // WPF OnBrowserFailure (BubbleCountWindow.xaml.cs:1070-1079): a loaded page's error never stands the engine down.
        Assert.False(BrowserVideoSurface.StoodDown);
        Assert.Equal(!unsafeFile, BrowserVideoGate.ShouldUseBrowser(game.Clip));
        Assert.Equal(unsafeFile ? 0 : 1, game.Completed);
        Assert.Equal(unsafeFile ? 1 : 0, game.Skipped);
        Assert.Empty(BubbleCountWindow.OpenWindows);
        Assert.Empty(BubbleCountResultWindow.OpenWindows);
        return Task.CompletedTask;
    });
    /// <summary>A clip the web view cannot show starts the same round again without the web view, on a strict retry clip too.
    /// LibVLC is missing here, so that second start fails: a skip, never a loss.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AClipTheWebViewCannotShowRestartsTheRoundWithoutIt(bool retry) => AvaloniaTestDispatcher.RunAsync(() => {
        EnsureApp();
        using var game = new BrowserGame();
        using var noVlc = new SharedVlc(null);
        var (create, surfaces, opened) = (BrowserVideoSurface.Create, 0, new List<BubbleCountWindow>());
        BrowserVideoSurface.Create = () => { surfaces++; return create(); };
        using var watch = global::Avalonia.Controls.Window.WindowOpenedEvent.AddClassHandler<BubbleCountWindow>((w, _) => opened.Add(w));
        BubbleCountWindow.ShowOnAllMonitors(game.Clip, BubbleCountScheduler.Difficulty.Easy, true,
            _ => game.Completed++, () => game.Skipped++, retry: retry);
        var browser = Assert.Single(BubbleCountWindow.OpenWindows).Browser!;
        browser.View.OnNavigationCompleted(BrowserVideoSurface.Page);
        Send(browser, "error", code: 101);
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal((2, 1), (opened.Count, surfaces));
        Assert.Equal((0, 1), (game.Completed, game.Skipped));
        Assert.Empty(BubbleCountWindow.OpenWindows);
        Assert.False(BrowserVideoSurface.SessionActive);
        Assert.Empty(BubbleCountResultWindow.OpenWindows);
        return Task.CompletedTask;
    });
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task FailedInitializationAndNativeCloseResolveOnce(bool nativeClose) => AvaloniaTestDispatcher.RunAsync(async () => {
        EnsureApp();
        using var game = new BrowserGame();
        var pending = new TaskCompletionSource<string?>();
        BrowserVideoSurface.Create = () => new BrowserVideoSurface(_ => pending.Task);
        BubbleCountWindow.ShowOnAllMonitors(game.Clip, BubbleCountScheduler.Difficulty.Easy, true,
            ok => { Assert.False(ok); game.Completed++; });
        var w = Assert.Single(BubbleCountWindow.OpenWindows);
        var browser = w.Browser!;
        browser.View.OnNavigationCompleted(BrowserVideoSurface.Page);
        if (nativeClose) w.Close();
        pending.SetResult(null);
        for (var i = 0; i < 100 && game.Completed == 0; i++) await Task.Delay(10);
        Send(browser, "error", code: 4); Send(browser, "ended");
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, game.Completed);
        Assert.False(BrowserVideoSurface.SessionActive);
        Assert.Empty(BubbleCountWindow.OpenWindows);
        Assert.Empty(BubbleCountResultWindow.OpenWindows);
        Assert.False(BrowserUnsafeVideoCache.Contains(game.Clip));
        // The page navigated, then its start script failed: WPF "surface init failed" (:942, blameFile: false) leaves
        // the engine up for the next clip.
        Assert.False(BrowserVideoSurface.StoodDown);
    });
    /// <summary>y39: a player page that never navigated before the 20 s start deadline is this head's form of WPF's dead
    /// browser environment (BrowserVideoEngine.IsAvailable :206-208), the same rule the mandatory video overlay keeps:
    /// the game ends once, the file is not blamed and the engine stands down.</summary>
    [Fact]
    public Task APlayerPageThatNeverLoadedStandsTheEngineDown() => AvaloniaTestDispatcher.RunAsync(() => {
        EnsureApp();
        using var game = new BrowserGame();
        BubbleCountWindow.ShowOnAllMonitors(game.Clip, BubbleCountScheduler.Difficulty.Easy, true,
            ok => { Assert.False(ok); game.Completed++; });
        var primary = Assert.Single(BubbleCountWindow.OpenWindows);
        var browser = primary.Browser!;
        Assert.False(browser.PageLoaded);
        typeof(BrowserVideoSurface).GetMethod("Fail", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(browser, new object[] { false });
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, game.Completed);
        Assert.True(BrowserVideoSurface.StoodDown);
        Assert.Equal(0, BrowserVideoSurface.ProcessFailures);
        Assert.False(BrowserUnsafeVideoCache.Contains(game.Clip));
        Assert.Empty(BubbleCountWindow.OpenWindows);
        return Task.CompletedTask;
    });
    [Theory]
    [InlineData(false, "Escape")]
    [InlineData(true, "Pause")]
    public Task MirrorPanicKeyReachesPanic(bool strict, string key) => AvaloniaTestDispatcher.RunAsync(() => {
        EnsureApp();
        using var game = new BrowserGame();
        var listener = BubbleCountWindow.PanicListenerLive;
        var scheduler = CoreEngine.BubbleCount;
        try {
            CoreEngine.BubbleCount = null;
            game.Settings.Current.PanicKeyEnabled = true;
            game.Settings.Current.PanicKey = "Pause";
            BubbleCountWindow.PanicListenerLive = () => false;
            BubbleCountWindow.ShowOnAllMonitors(game.Clip, BubbleCountScheduler.Difficulty.Easy, strict, _ => game.Completed++);
            var primary = Assert.Single(BubbleCountWindow.OpenWindows);
            var mirror = new BubbleCountWindow(game.Clip, BubbleCountScheduler.Difficulty.Easy, strict, _ => { }, isPrimary: false);
            typeof(BubbleCountWindow).GetField("_useBrowser", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(mirror, true);
            mirror.Show();
            var browser = mirror.Browser!;
            browser.View.OnNavigationCompleted(BrowserVideoSurface.Page);
            browser.View.OnWebMessage(JsonSerializer.Serialize(new { session = browser.SessionId, type = "key", key }));
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.False(primary.IsVisible);
            Assert.False(mirror.IsVisible);
        }
        finally { BubbleCountWindow.PanicListenerLive = listener; CoreEngine.BubbleCount = scheduler; }
        return Task.CompletedTask;
    });
    [Theory]
    [InlineData(false, "Escape", true, true)]
    [InlineData(true, "Escape", true, false)]
    [InlineData(false, "7", false, false)]
    [InlineData(true, "7", false, false)]
    public Task BrowserKeysUseStrictAndPanicPolicies(bool strict, string key, bool listener, bool dismiss) => AvaloniaTestDispatcher.RunAsync(() => {
        EnsureApp();
        using var game = new BrowserGame();
        game.Settings.Current.PanicKeyEnabled = true;
        game.Settings.Current.PanicKey = "Pause";
        BubbleCountWindow.PanicListenerLive = () => listener;
        BubbleCountWindow.ShowOnAllMonitors(game.Clip, BubbleCountScheduler.Difficulty.Easy, strict, _ => game.Completed++);
        var browser = Assert.Single(BubbleCountWindow.OpenWindows).Browser!;
        browser.View.OnNavigationCompleted(BrowserVideoSurface.Page);
        browser.View.OnWebMessage(JsonSerializer.Serialize(new { session = browser.SessionId, type = "key", key }));
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(dismiss ? 1 : 0, game.Completed);
        Assert.Equal(!dismiss, BubbleCountWindow.IsAnyOpen());
        return Task.CompletedTask;
    });
    [Fact]
    public Task MissingNativeAndFailedBrowserConstructionCompletesOnceThenSkips() => AvaloniaTestDispatcher.RunAsync(async () => {
        EnsureApp();
        using var game = new BrowserGame();
        var host = BubbleCountHost.Instance;
        var shared = typeof(LibVlcAudio).GetProperty("Shared", BindingFlags.Static | BindingFlags.NonPublic)!;
        var (previous, scheduler) = (shared.GetValue(null), new BubbleCountScheduler(host, library: () => new[] { game.Clip }));
        shared.SetValue(null, null);
        try {
            (game.Settings.Current.BubbleCountStrictLock, game.Settings.Current.MercySystemEnabled) = (true, false);
            BrowserVideoSurface.Create = () => null;
            Assert.True(host.CanPlayPath(game.Clip));
            BubbleCountWindow.ShowOnAllMonitors(game.Clip, BubbleCountScheduler.Difficulty.Easy, true,
                ok => { Assert.False(ok); game.Completed++; });
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();   // playback, and its failure, start on Loaded
            Assert.Equal(1, game.Completed);
            var skipped = 0;
            BubbleCountWindow.ShowOnAllMonitors(game.Clip + ".missing", BubbleCountScheduler.Difficulty.Easy, true,
                _ => game.Completed++, () => skipped++, retry: true);
            Assert.Equal(1, skipped);
            Assert.Equal(1, game.Completed);
            Assert.True(BrowserVideoSurface.StoodDown);
            Assert.False(host.CanPlayPath(game.Clip));
            scheduler.Trigger(forceTest: true);
            for (var n = 0; n < 200 && scheduler.IsBusy; n++) await Task.Delay(10);
            Assert.False(scheduler.IsBusy);
            Assert.Empty(host.Messages);
            Assert.Empty(BubbleCountWindow.OpenWindows);
            Assert.Equal(1, game.Completed);
        }
        finally { scheduler.ForceCleanup(); shared.SetValue(null, previous); }
    });
    private static void Send(BrowserVideoSurface surface, string type, double durationMs = 0, int code = 0) =>
        surface.View.OnWebMessage(JsonSerializer.Serialize(new { session = surface.SessionId, type, durationMs, code }));
    private static void EnsureApp() {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia().WithInterFont()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }
    private sealed class SharedVlc : IDisposable {
        private static readonly PropertyInfo Property = typeof(LibVlcAudio).GetProperty("Shared", BindingFlags.Static | BindingFlags.NonPublic)!;
        private readonly object? _previous = Property.GetValue(null);
        internal SharedVlc(object? engine) => Property.SetValue(null, engine);
        public void Dispose() => Property.SetValue(null, _previous);
    }
    private sealed class BrowserGame : IDisposable {
        private readonly Func<string>? _assets = CorePaths.EffectiveAssetsProvider;
        private readonly Func<SettingsService?>? _settings = CoreSettings.ServiceProvider;
        private readonly Func<string, string?, bool>? _gate = BrowserVideoGate.EngineAccepts;
        private readonly Func<BrowserVideoSurface?> _create = BrowserVideoSurface.Create;
        private readonly bool _stoodDown = BrowserVideoSurface.StoodDown;
        private readonly int _processFailures = BrowserVideoSurface.ProcessFailures;
        private readonly string _dir = Directory.CreateTempSubdirectory("ccp-bcount-browser-").FullName;
        internal readonly SettingsService Settings = new();
        internal int Completed, Skipped;
        internal string Clip => Path.Combine(_dir, "clip.mp4");
        internal BrowserGame() {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Assets", "bubblecount-2s.mp4"), Clip);
            CorePaths.EffectiveAssetsProvider = () => _dir;
            CoreSettings.ServiceProvider = () => Settings;
            (Settings.Current.BrowserVideoEngineEnabled, Settings.Current.AudioOutputDeviceId, Settings.Current.DualMonitorEnabled, Settings.Current.MasterVolume) = (true, "", false, 75);
            BrowserVideoSurface.StoodDown = false;
            BrowserVideoSurface.ProcessFailures = 0;
            BrowserVideoGate.EngineAccepts = (p, k) => !BrowserUnsafeVideoCache.Contains(p, k) && BrowserVideoSurface.Map(p) != null;
            BrowserVideoSurface.Create = () => { return new BrowserVideoSurface(_ => Task.FromResult<string?>("true")); };
        }
        public void Dispose() {
            BubbleCountWindow.ForceCloseAll();
            BubbleCountResultWindow.ForceCloseAll();
            BrowserVideoSurface.StoodDown = _stoodDown;
            BrowserVideoSurface.ProcessFailures = _processFailures;
            (BrowserVideoSurface.Create, BrowserVideoGate.EngineAccepts, CorePaths.EffectiveAssetsProvider, CoreSettings.ServiceProvider) = (_create, _gate, _assets, _settings);
            Directory.Delete(_dir, true);
        }
    }
}
