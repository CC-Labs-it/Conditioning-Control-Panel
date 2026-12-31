using System;
using System.Threading.Tasks;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Browser;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

public sealed class BrowserInitialHomeTests
{
    private static Task Run(Action<MainShellWindow, SettingsTabView, WebHost, ModBrowser> check) =>
        RunAsync((shell, page, host, mod) => { check(shell, page, host, mod); return Task.CompletedTask; });

    private static Task RunAsync(Func<MainShellWindow, SettingsTabView, WebHost, ModBrowser, Task> check) =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            Assert.Equal(TestUserDataProfile.Root, CorePaths.UserData);
            if (Application.Current is null)
                AppBuilder.Configure<AvApp>().UseSkia().WithInterFont()
                    .With(AppFonts.Options(systemEmoji: false))
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            using var snapshot = new CoreModsSnapshot();
            var oldSettings = CoreSettings.ServiceProvider;
            var settings = new SettingsService();
            CoreSettings.ServiceProvider = () => settings;
            var oldOfflineMode = settings.Current.OfflineMode;
            settings.Current.OfflineMode = false;
            settings.Current.ActiveModId = BuiltInMods.CCPDefaultId;
            AvApp.StartMods();
            var manifest = AvApp.Mods!.ActiveMod.Manifest;
            var oldBrowser = manifest.Browser;
            manifest.Browser = new ModBrowser { DefaultUrl = "https://hypnotube.com/mod-home", ShowBambiCloudOption = false };
            MainShellWindow? shell = null;
            try
            {
                shell = new MainShellWindow();
                shell.Show();
                shell.ShowTab("settings");
                Dispatcher.UIThread.RunJobs();
                var page = shell.Named<SettingsTabView>("SettingsTab")!;
                await check(shell, page, page.FindControl<WebHost>("BrowserWebHost")!, manifest.Browser);
            }
            finally
            {
                shell?.Close();
                Dispatcher.UIThread.RunJobs();
                manifest.Browser = oldBrowser;
                settings.Current.OfflineMode = oldOfflineMode;
                settings.SaveImmediate();
                settings.SealForReset();
                CoreSettings.ServiceProvider = oldSettings;
                AvApp.ResetReleaseContent();
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CleanupRestoresPersistedOfflineMode(bool callbackFails)
    {
        var snapshot = ProcessStateSnapshot.Take();
        try
        {
            var settings = new SettingsService();
            settings.Current.OfflineMode = false;
            settings.SaveImmediate();
            async Task Exercise() => await RunAsync((shell, page, host, mod) =>
            {
                CoreSettings.Current.OfflineMode = true;
                if (callbackFails) throw new InvalidOperationException("expected");
                return Task.CompletedTask;
            });
            if (callbackFails) await Assert.ThrowsAsync<InvalidOperationException>(Exercise);
            else await Exercise();
            Assert.False(new SettingsService().Current.OfflineMode);
        }
        finally { snapshot.Restore(); }
    }

    [Fact]
    public Task AppAutoplayCutIsDeferredWithoutPlaybackCap() => Run((shell, page, host, mod) =>
        WithVideoSettings(() =>
    {
        var scripts = new System.Collections.Generic.List<string>();
        host.ScriptInvoker = script => { scripts.Add(script); return Task.FromResult<string?>(null); };
        host.NavigationInvoker = _ => true;
        shell.BrowserAutoPlayDelay = () => Task.CompletedTask;
        CoreSettings.Current.VideoMaxDurationSeconds = 30;
        CoreSettings.Current.VideoCutRandomStart = true;
        string Start(bool user)
        {
            Assert.True(shell.NavigateToUrlInBrowser("http://127.0.0.1:9/video", true, user));
            host.OnNavigationCompleted(new Uri("http://127.0.0.1:9/video"));
            var script = scripts.FindLast(x => x.Contains("const cutRequest ="))!;
            if (user) Assert.Equal(WebHostTakeover.VideoAutoPlayScript, script);
            else Assert.StartsWith(WebHost.CarrierShim, script);
            return script.Split("const cutRequest = '")[1].Split("'")[0];
        }
        void Report(string token) => host.OnWebMessage("{\"type\":\"ccpCutMetadata\",\"request\":\"" + token + "\",\"dur\":120}");
        int Seeks() => scripts.FindAll(x => x.Contains("if(window.__ccpCutRequest===")).Count;
        var first = Start(false);
        Report(first); Report(first);
        Assert.Equal(0, Seeks());
        var user = Start(true);
        Report(user);
        Assert.Equal(0, Seeks());
        CoreSettings.Current.VideoCutRandomStart = false;
        var disabled = Start(false);
        Report(disabled);
        Assert.Equal(0, Seeks());
        CoreSettings.Current.VideoCutRandomStart = true;
        var stale = Start(false);
        Start(false);
        Report(stale);
        Assert.Equal(0, Seeks());
        var panic = Start(false);
        shell.PanicPauseBrowserMedia();
        Report(panic);
        Assert.Equal(0, Seeks());
    }));

    [Fact]
    public Task BrowserZoomAndFoldControlsHaveSeparateHitAreas() => Run((shell, page, host, mod) =>
    {
        shell.Width = 1600;
        shell.RevealDashboardBrowser("test"); // folded, the strip keeps only its label and the pill
        shell.CompleteTabTransition();
        shell.UpdateLayout();
        var minus = page.FindControl<Button>("BtnBrowserZoomOut")!;
        var plus = page.FindControl<Button>("BtnBrowserZoomIn")!;
        var fold = page.FindControl<Button>("BtnFoldBrowser")!;
        var reload = page.FindControl<Button>("BtnReloadBrowser")!;
        Assert.IsType<IconGlyph>(minus.Content);
        Assert.IsType<IconGlyph>(plus.Content);
        Assert.True(plus.Bounds.Width > 0);
        Assert.True(fold.Bounds.Width > 0);
        var plusRight = plus.TranslatePoint(new Point(plus.Bounds.Width, 0), page)!.Value.X;
        var foldLeft = fold.TranslatePoint(default, page)!.Value.X;
        Assert.True(plusRight <= foldLeft, $"Zoom ends at {plusRight}, fold starts at {foldLeft}");
        var foldRight = fold.TranslatePoint(new Point(fold.Bounds.Width, 0), page)!.Value.X;
        var clip = (Control)((Control)fold.Parent!).Parent!;
        Assert.True(clip.ClipToBounds);
        var clipLeft = clip.TranslatePoint(default, page)!.Value.X;
        var clipRight = clip.TranslatePoint(new Point(clip.Bounds.Width, 0), page)!.Value.X;
        Assert.True(foldLeft - 4 >= clipLeft && foldRight + 4 <= clipRight,
            $"Fold {foldLeft}..{foldRight} lacks halo space in clip {clipLeft}..{clipRight}");
        var webcam = page.FindControl<Button>("BtnWebcamTracking")!;
        var webcamLeft = webcam.TranslatePoint(default, page)!.Value.X;
        Assert.True(foldRight <= webcamLeft, $"Fold ends at {foldRight}, webcam starts at {webcamLeft}");
        var reloadRight = reload.TranslatePoint(new Point(reload.Bounds.Width, 0), page)!.Value.X;
        var minusLeft = minus.TranslatePoint(default, page)!.Value.X;
        Assert.True(reloadRight <= minusLeft, $"Reload ends at {reloadRight}, zoom starts at {minusLeft}");
        var zoomCentre = plus.TranslatePoint(new Point(0, plus.Bounds.Height / 2), page)!.Value.Y;
        var foldCentre = fold.TranslatePoint(new Point(0, fold.Bounds.Height / 2), page)!.Value.Y;
        var reloadCentre = reload.TranslatePoint(new Point(0, reload.Bounds.Height / 2), page)!.Value.Y;
        Assert.InRange(Math.Abs(zoomCentre - foldCentre), 0, 1);
        Assert.InRange(Math.Abs(zoomCentre - reloadCentre), 0, 1);
    });

    [Fact]
    public Task BrowserToolbarZoomStepsClampsAndPanicCancelsPendingWork() => Run((shell, page, host, mod) =>
    {
        var minus = page.FindControl<Button>("BtnBrowserZoomOut")!;
        var plus = page.FindControl<Button>("BtnBrowserZoomIn")!;
        void Click(Button button) => button.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var before = host.BrowserZoom;
        Click(plus);
        Assert.Equal(before, host.BrowserZoom); // no engine
        host.ScriptInvoker = _ => Task.FromResult<string?>(null);
        System.Threading.CancellationToken pending = default;
        double native = 1;
        host.ZoomInvoker = (value, token) => { native = value; pending = token; };
        host.ZoomStepInvoker = (direction, token, done) =>
        {
            pending = token;
            native = Math.Round(Math.Clamp(native + direction * 0.1, 0.25, 5.0), 2);
            done(native);
        };
        host.BrowserZoomAdapterReady();
        host.SetBrowserZoom(0.5);
        Click(plus);
        Assert.Equal(0.6, host.BrowserZoom);
        Click(minus);
        Assert.Equal(0.5, host.BrowserZoom);
        host.SetBrowserZoom(0.25);
        Click(minus);
        Assert.Equal(0.25, host.BrowserZoom);
        host.SetBrowserZoom(5.0);
        Click(plus);
        Assert.Equal(5.0, host.BrowserZoom);
        Assert.False(pending.IsCancellationRequested);
        foreach (var surface in PanicSurfaces.All)
            if (surface.Id == "browser-media") surface.Stop(shell);
        Assert.True(pending.IsCancellationRequested);
    });

    [Fact]
    public Task ToolbarZoomUsesTheCurrentNativeValue() => Run((shell, page, host, mod) =>
    {
        host.ScriptInvoker = _ => Task.FromResult<string?>(null);
        double native = 1;
        host.ZoomInvoker = (value, _) => native = value;
        host.ZoomStepInvoker = (direction, _, completed) =>
        {
            native = Math.Round(Math.Clamp(native + direction * 0.1, 0.25, 5.0), 2);
            completed(native);
        };
        host.BrowserZoomAdapterReady();
        host.SetBrowserZoom(0.5);
        native = 1.4; // a Ctrl+scroll change made inside the browser
        page.FindControl<Button>("BtnBrowserZoomIn")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(1.5, native);
        Assert.Equal(1.5, host.BrowserZoom);
    });

    [Fact]
    public Task ToolbarZoomBeforeAdapterReadyIsDiscarded() => Run((shell, page, host, mod) =>
    {
        host.ScriptInvoker = _ => Task.FromResult<string?>(null);
        var steps = 0;
        host.ZoomStepInvoker = (_, _, _) => steps++;
        var plus = page.FindControl<Button>("BtnBrowserZoomIn")!;
        plus.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(0, steps);
        Assert.Null(host.BrowserZoom);
        host.BrowserZoomAdapterReady();
        Assert.Equal(0, steps); // the earlier click must not be replayed
        plus.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(1, steps);
    });

    [Fact]
    public Task AppTakeoverCutSeeksOnceAndPanicCancelsPendingSeek() => WithIsolatedBrowserMediaSession(() => Run((shell, page, host, mod) =>
        WithVideoSettings(() =>
    {
        var media = ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared;
        var scripts = new System.Collections.Generic.List<string>();
        host.ScriptInvoker = script => { scripts.Add(script); return Task.FromResult<string?>(null); };
        host.NavigationInvoker = _ => true;
        shell.BrowserAutoPlayDelay = () => Task.CompletedTask;
        CoreSettings.Current.VideoMaxDurationSeconds = 30;
        CoreSettings.Current.VideoCutRandomStart = true;
        string Start()
        {
            media.ReplaceSession(ConditioningControlPanel.Services.Browser.BrowserMediaSession.MediaOwner.Remote, true);
            Assert.True(shell.NavigateToUrlInBrowser("http://127.0.0.1:9/video", true, false));
            host.OnNavigationCompleted(new Uri("http://127.0.0.1:9/video"));
            return scripts.FindLast(x => x.Contains("const cutRequest ="))!.Split("const cutRequest = '")[1].Split("'")[0];
        }
        void Report(string token) => host.OnWebMessage("{\"type\":\"ccpCutMetadata\",\"request\":\"" + token + "\",\"dur\":120}");
        int Seeks() => scripts.FindAll(x => x.Contains("if(window.__ccpCutRequest===")).Count;
        try
        {
            var first = Start();
            Report(first); Report(first);
            Assert.Equal(1, Seeks());
            var pending = Start();
            PanicSurfaces.All.Single(s => s.Id == "browser-media").Stop(shell);
            Report(pending);
            Assert.Equal(1, Seeks());
        }
        finally { media.OnMediaStopped("test"); }
    })));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TakeoverCutTestPreservesPriorBrowserSession(bool playing)
    {
        var original = BrowserMediaSession.Shared;
        var prior = new BrowserMediaSession(new BubbleCountQueueTests.Clock());
        var settings = CoreSettings.Current;
        var (protect, grace) = (settings.ProtectBrowserVideoPlayback, settings.BrowserVideoGraceSeconds);
        try
        {
            (settings.ProtectBrowserVideoPlayback, settings.BrowserVideoGraceSeconds) = (true, 120);
            if (playing)
            {
                prior.ReplaceSession(BrowserMediaSession.MediaOwner.Autonomy, true);
                prior.OnMediaPlaying(120);
            }
            BrowserMediaSession.Shared = prior;
            var defer = prior.ShouldDeferNewVideo;
            await AppTakeoverCutSeeksOnceAndPanicCancelsPendingSeek();
            Assert.Same(prior, BrowserMediaSession.Shared);
            Assert.Equal(playing, prior.IsPlaying);
            Assert.Equal(playing, prior.IsTakeover);
            Assert.Equal(playing, prior.HoldsScreen);
            Assert.Equal(defer, prior.ShouldDeferNewVideo);
        }
        finally
        {
            BrowserMediaSession.Shared = original;
            prior.OnMediaStopped("test");
            (settings.ProtectBrowserVideoPlayback, settings.BrowserVideoGraceSeconds) = (protect, grace);
        }
    }

    [Fact]
    public async Task IsolatedBrowserSessionIsRestoredAfterFailure()
    {
        var original = BrowserMediaSession.Shared;
        await Assert.ThrowsAsync<InvalidOperationException>(() => WithIsolatedBrowserMediaSession(() =>
        {
            Assert.NotSame(original, BrowserMediaSession.Shared);
            BrowserMediaSession.Shared.ReplaceSession(BrowserMediaSession.MediaOwner.Remote, true);
            throw new InvalidOperationException("test cleanup");
        }));
        Assert.Same(original, BrowserMediaSession.Shared);
    }

    private static async Task WithIsolatedBrowserMediaSession(Func<Task> run)
    {
        var original = BrowserMediaSession.Shared;
        var isolated = new BrowserMediaSession();
        BrowserMediaSession.Shared = isolated;
        try { await run(); }
        finally
        {
            try { isolated.OnMediaStopped("test"); }
            finally { BrowserMediaSession.Shared = original; }
        }
    }

    private static void WithVideoSettings(Action check)
    {
        var settings = CoreSettings.Current;
        var oldLimit = settings.VideoMaxDurationSeconds;
        var oldRandom = settings.VideoCutRandomStart;
        try { check(); }
        finally
        {
            settings.VideoMaxDurationSeconds = oldLimit;
            settings.VideoCutRandomStart = oldRandom;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task VideoCutSettingsAreRestoredEvenOnFailure(bool fail) => Run((shell, page, host, mod) =>
    {
        var settings = CoreSettings.Current;
        var originalLimit = settings.VideoMaxDurationSeconds;
        var originalRandom = settings.VideoCutRandomStart;
        void Change()
        {
            settings.VideoMaxDurationSeconds = originalLimit == 30 ? 60 : 30;
            settings.VideoCutRandomStart = !originalRandom;
            if (fail) throw new InvalidOperationException("test cleanup");
        }
        if (fail) Assert.Throws<InvalidOperationException>(() => WithVideoSettings(Change));
        else WithVideoSettings(Change);
        Assert.Equal(originalLimit, settings.VideoMaxDurationSeconds);
        Assert.Equal(originalRandom, settings.VideoCutRandomStart);
    });

    [Fact]
    public Task AdapterReadyBeforeFirstPageCompletesMakesNextLinkHalf() => Run((shell, page, host, mod) =>
    {
        double applied = 0;
        host.ZoomInvoker = (zoom, _) => applied = zoom;
        shell.NavigateToUrlInBrowser("http://127.0.0.1:9/first");
        host.BrowserZoomAdapterReady();
        Assert.True(host.BrowserZoomReady);
        Assert.Equal(0.75, applied);
        shell.NavigateToUrlInBrowser("http://127.0.0.1:9/second");
        Assert.Equal(0.5, host.BrowserZoom);
        Assert.Equal(0.5, applied);
    });

    [Fact]
    public Task UserZoomDuringLoadingSurvivesCompletion() => Run((shell, page, host, mod) =>
    {
        double actualZoom = 0;
        host.ZoomInvoker = (zoom, _) => actualZoom = zoom;
        host.BrowserZoomAdapterReady();
        shell.NavigateToUrlInBrowser("http://127.0.0.1:9/");
        Assert.Equal(0.75, actualZoom);
        actualZoom = 0.9;
        host.OnNavigationCompleted(new Uri("http://127.0.0.1:9/"));
        Assert.Equal(0.9, actualZoom);
    });

    [Fact]
    public Task LaterLinkBeforeInitializationAppliesHalfWhenReady() => Run((shell, page, host, mod) =>
    {
        double applied = 0;
        host.ZoomInvoker = (zoom, _) => applied = zoom;
        Assert.True(shell.NavigateToUrlInBrowser("http://127.0.0.1:9/one"));
        Assert.Equal(0.75, host.BrowserZoom);
        Assert.Equal(0, applied);
        Assert.True(shell.NavigateToUrlInBrowser("http://127.0.0.1:9/two"));
        Assert.Equal("http://127.0.0.1:9/two", host.Source!.AbsoluteUri);
        host.BrowserZoomAdapterReady();
        Assert.Equal(0.5, applied);
        Assert.Equal(0.5, host.BrowserZoom);
    });

    [Fact]
    public Task AdditionalLinksWhileInitializingKeepHalfZoom() => Run((shell, page, host, mod) =>
    {
        double applied = 0;
        host.ZoomInvoker = (zoom, _) => applied = zoom;
        shell.NavigateToUrlInBrowser("http://127.0.0.1:9/one");
        shell.NavigateToUrlInBrowser("http://127.0.0.1:9/two");
        shell.NavigateToUrlInBrowser("http://127.0.0.1:9/three");
        Assert.Equal("http://127.0.0.1:9/three", host.Source!.AbsoluteUri);
        host.BrowserZoomAdapterReady();
        Assert.Equal(0.5, host.BrowserZoom);
        Assert.Equal(0.5, applied);
    });

    [Fact]
    public Task SiteToggleDuringInitializationKeepsInitialZoom() => Run((shell, page, host, mod) =>
    {
        double applied = 0;
        host.ZoomInvoker = (zoom, _) => applied = zoom;
        shell.NavigateToUrlInBrowser("http://127.0.0.1:9/one");
        var requests = host.NavigationRequests;
        shell.BrowserSiteToggle_Click(null, new global::Avalonia.Interactivity.RoutedEventArgs());
        Assert.Equal(requests + 1, host.NavigationRequests);
        host.BrowserZoomAdapterReady();
        Assert.Equal(0.75, applied);
    });

    [Fact]
    public Task LaterLinkUsesHalfZoom() => Run((shell, page, host, mod) =>
    {
        shell.NavigateToUrlInBrowser("http://127.0.0.1:9/one");
        host.BrowserZoomAdapterReady();
        host.OnNavigationCompleted(new Uri("http://127.0.0.1:9/one"));
        Assert.True(shell.NavigateToUrlInBrowser("http://127.0.0.1:9/two"));
        Assert.Equal(0.5, host.BrowserZoom);
    });

    [Fact]
    public Task CompanionLinkUsesLinkZoom() => Run((shell, page, host, mod) =>
    {
        shell.NavigateToUrlInBrowser("http://127.0.0.1:9/one");
        host.BrowserZoomAdapterReady();
        host.OnNavigationCompleted(new Uri("http://127.0.0.1:9/one"));
        Assert.Equal(0.75, host.BrowserZoom);
        _ = shell.NavigateCompanionUrlAsync("http://127.0.0.1:9/two");
        Assert.Equal(0.5, host.BrowserZoom);
    });

    [Fact]
    public Task InitialHomeUsesDefaultZoomAndReloadUsesHalf() => Run((shell, page, host, mod) =>
    {
        page.OnBrowserPromptClick();
        Assert.Equal(0.75, host.BrowserZoom);
        host.BrowserZoomAdapterReady();
        host.OnNavigationCompleted(new Uri(mod.DefaultUrl));
        shell.BtnReloadBrowser_Click(null, new global::Avalonia.Interactivity.RoutedEventArgs());
        Assert.Equal(0.5, host.BrowserZoom);
    });

    [Fact]
    public Task FailedFirstPageStillLeavesAnInitializedBrowser() => Run((shell, page, host, mod) =>
    {
        shell.NavigateToUrlInBrowser("http://127.0.0.1:9/");
        host.BrowserZoomAdapterReady();
        host.OnNavigationCompleted(new Uri("http://127.0.0.1:9/"), success: false);
        shell.NavigateToUrlInBrowser("http://127.0.0.1:9/next");
        Assert.Equal(0.5, host.BrowserZoom);
    });

    [Fact]
    public Task OfflineRefusalDoesNotConsumeInitialZoom() => Run((shell, page, host, mod) =>
    {
        CoreSettings.Current.OfflineMode = true;
        Assert.False(shell.NavigateToUrlInBrowser("http://127.0.0.1:9/"));
        Assert.Null(host.BrowserZoom);
        CoreSettings.Current.OfflineMode = false;
        Assert.True(shell.NavigateToUrlInBrowser("http://127.0.0.1:9/"));
        Assert.Equal(0.75, host.BrowserZoom);
        CoreSettings.Current.OfflineMode = true;
        Assert.False(shell.NavigateToUrlInBrowser("http://127.0.0.1:9/blocked"));
        Assert.Equal(0.75, host.BrowserZoom);
        CoreSettings.Current.OfflineMode = false;
        Assert.True(shell.NavigateToUrlInBrowser("http://127.0.0.1:9/next"));
        Assert.Equal(0.5, host.BrowserZoom);
    });

    [Fact]
    public Task AdapterReadinessAppliesDeferredZoomBeforeCompletion() => Run((shell, page, host, mod) =>
    {
        double applied = 0;
        host.ZoomInvoker = (zoom, _) => applied = zoom;
        shell.NavigateToUrlInBrowser("http://127.0.0.1:9/");
        Assert.Equal(0, applied);
        host.BrowserZoomAdapterReady();
        host.OnNavigationCompleted(new Uri("http://127.0.0.1:9/"));
        Assert.Equal(host.BrowserZoom, applied);
    });

    [Fact]
    public Task InPageNavigationDoesNotOverrideTheUsersZoom() => Run((shell, page, host, mod) =>
    {
        var calls = 0;
        host.ZoomInvoker = (_, _) => calls++;
        host.BrowserZoomAdapterReady();
        shell.NavigateToUrlInBrowser("http://127.0.0.1:9/");
        host.OnNavigationCompleted(new Uri("http://127.0.0.1:9/"));
        calls = 0;
        host.OnNavigationCompleted(new Uri("http://127.0.0.1:9/next"));
        Assert.Equal(0, calls);
    });

    [Fact]
    public Task RecreatedAdapterReappliesZoom() => Run((shell, page, host, mod) =>
    {
        var calls = 0;
        host.ZoomInvoker = (_, _) => calls++;
        host.BrowserZoomAdapterReady();
        shell.NavigateToUrlInBrowser("http://127.0.0.1:9/");
        host.OnNavigationCompleted(new Uri("http://127.0.0.1:9/"));
        host.BrowserZoomAdapterDestroyed();
        calls = 0;
        host.BrowserZoomAdapterReady();
        host.OnNavigationCompleted(new Uri("http://127.0.0.1:9/"));
        Assert.Equal(1, calls);
    });

    [Fact]
    public Task AdapterTeardownFromWorkerRunsOnDispatcher() => Run((shell, page, host, mod) =>
    {
        System.Threading.CancellationToken pending = default;
        host.ZoomInvoker = (_, token) => pending = token;
        host.BrowserZoomAdapterReady();
        shell.NavigateToUrlInBrowser("http://127.0.0.1:9/");
        Task.Run(host.BrowserZoomAdapterDestroyed).GetAwaiter().GetResult();
        Assert.False(pending.IsCancellationRequested);
        Dispatcher.UIThread.RunJobs();
        Assert.True(pending.IsCancellationRequested);
    });

    [Fact]
    public Task DelayedAdapterTeardownDoesNotCancelNewerZoom() => Run((shell, page, host, mod) =>
    {
        System.Threading.CancellationToken pending = default;
        host.ZoomInvoker = (_, token) => pending = token;
        host.BrowserZoomAdapterReady();
        shell.NavigateToUrlInBrowser("http://127.0.0.1:9/one");
        Task.Run(host.BrowserZoomAdapterDestroyed).GetAwaiter().GetResult();
        shell.NavigateToUrlInBrowser("http://127.0.0.1:9/two");
        Dispatcher.UIThread.RunJobs();
        Assert.False(pending.IsCancellationRequested);
    });

    [Fact]
    public Task ZoomDoesNotDisableStrictLock() => Run((shell, page, host, mod) =>
    {
        CoreSettings.Current.StrictLockEnabled = true;
        shell.NavigateToUrlInBrowser("http://127.0.0.1:9/");
        Assert.True(CoreSettings.Current.StrictLockEnabled);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task PanicAndCloseCancelPendingZoomAndLateCompletions(bool close) => Run((shell, page, host, mod) =>
    {
        var calls = 0;
        System.Threading.CancellationToken pending = default;
        host.ZoomInvoker = (_, token) => { calls++; pending = token; };
        host.BrowserZoomAdapterReady();
        Assert.True(shell.NavigateToUrlInBrowser("http://127.0.0.1:9/"));
        Assert.Equal(1, calls);
        Assert.False(pending.IsCancellationRequested);
        if (close) shell.Close(); else PanicSurfaces.StopAll("zoom test", shell);
        Assert.True(pending.IsCancellationRequested);
        host.OnNavigationCompleted(new Uri("http://127.0.0.1:9/"));
        Assert.Equal(1, calls);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task PanicOrCloseBeforeAdapterReadyCancelsDeferredZoom(bool close) => Run((shell, page, host, mod) =>
    {
        var calls = 0;
        host.ZoomInvoker = (_, _) => calls++;
        shell.NavigateToUrlInBrowser("http://127.0.0.1:9/");
        shell.NavigateToUrlInBrowser("http://127.0.0.1:9/next");
        Assert.Equal(0.5, host.BrowserZoom);
        Assert.Equal(0, calls);
        if (close) shell.Close(); else PanicSurfaces.StopAll("zoom test", shell);
        host.BrowserZoomAdapterReady();
        Assert.Equal(0, calls);
    });

    [Fact]
    public Task ZoomNavigationDoesNotReleaseLockdownOrStrictLock() => Run((shell, page, host, mod) =>
    {
        var previous = LockdownService.Current;
        var strict = CoreSettings.Current.StrictLockEnabled;
        var force = CoreSettings.Current.LockdownForceStrictLock;
        using var lockdown = new LockdownService();
        try
        {
            LockdownService.Current = lockdown;
            CoreSettings.Current.StrictLockEnabled = true;
            CoreSettings.Current.LockdownForceStrictLock = false;
            lockdown.Activate(TimeSpan.FromMinutes(30));
            Assert.True(shell.NavigateToUrlInBrowser("http://127.0.0.1:9/"));
            Assert.False(shell.RunVoicePanic());
            Assert.True(lockdown.IsActive);
            Assert.True(CoreSettings.Current.StrictLockEnabled);
        }
        finally
        {
            if (lockdown.IsActive) lockdown.Deactivate();
            LockdownService.Current = previous;
            CoreSettings.Current.StrictLockEnabled = strict;
            CoreSettings.Current.LockdownForceStrictLock = force;
        }
    });

    [Fact]
    public Task FirstPromptUsesTheModsExactDefaultWhileReloadUsesTheSelectedSiteHome() => Run((shell, page, host, mod) =>
    {
        Assert.Null(host.Source); // synchronization alone never loads the browser
        page.OnBrowserPromptClick();
        Assert.Equal(mod.DefaultUrl, host.Source!.AbsoluteUri);
        var requests = host.NavigationRequests;
        page.OnBrowserPromptClick();
        Assert.Equal("https://hypnotube.com/", host.Source!.AbsoluteUri);
        Assert.Equal(requests + 1, host.NavigationRequests);
    });

    // WPF BrowserLoadingText_Click (MainWindow.Browser.cs:287-290) runs InitializeBrowserAsync, which returns at once
    // for a running browser: the popped-out prompt only names the ⧉ button, and clicking the prompt does nothing.
    [Fact]
    public Task PoppedOutPromptClickLeavesThePopoutAlone() => Run((shell, page, host, mod) =>
    {
        shell.BtnPopOutBrowser_Click(page, new global::Avalonia.Interactivity.RoutedEventArgs());
        Assert.True(shell.IsBrowserPoppedOut);
        var popout = Assert.IsAssignableFrom<Window>(TopLevel.GetTopLevel(host));
        Assert.NotSame(shell, popout);
        Dispatcher.UIThread.RunJobs();
        int raised = 0;
        popout.Activated += (_, _) => raised++;
        var requests = host.NavigationRequests;
        page.OnBrowserPromptClick();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, raised); // the pop-out was not raised over the panel
        Assert.True(shell.IsBrowserPoppedOut);
        Assert.Equal(requests, host.NavigationRequests);
        popout.Close();
        Dispatcher.UIThread.RunJobs();
    });

    [Fact]
    public Task FirstPopoutUsesTheModsExactDefaultWithoutASecondNavigation() => Run((shell, page, host, mod) =>
    {
        shell.BtnPopOutBrowser_Click(page, new global::Avalonia.Interactivity.RoutedEventArgs());
        Assert.Equal(mod.DefaultUrl, host.Source!.AbsoluteUri);
        Assert.Equal(1, host.NavigationRequests);
    });

    [Fact]
    public Task OfflineFirstPromptKeepsTheHostUnloaded() => Run((shell, page, host, mod) =>
    {
        CoreSettings.Current.OfflineMode = true;
        page.OnBrowserPromptClick();
        Assert.Null(host.Source);
        Assert.Equal(0, host.NavigationRequests);
    });

    [Theory]
    [InlineData("label_click_to_connect_to_0")]
    [InlineData("label_browser_disabled_in_offline_mode")]
    [InlineData("label_browser_popped_out_nclick_to_focus_window")]
    public Task PromptUsesBareCopyAndKeepsItsLanguageBinding(string key) => Run((shell, page, host, mod) =>
    {
        if (key == "label_browser_disabled_in_offline_mode") CoreSettings.Current.OfflineMode = true;
        if (key == "label_browser_popped_out_nclick_to_focus_window")
            shell.BtnPopOutBrowser_Click(page, new global::Avalonia.Interactivity.RoutedEventArgs());
        page.SyncBrowserPrompt();
        var prompt = page.FindControl<TextBlock>("BrowserLoadingText")!;
        var loc = LocalizationManager.Instance;
        var language = loc.CurrentLanguage;
        string Expected() => key == "label_click_to_connect_to_0" ? IconText.BareLoc(key, "HypnoTube") : IconText.BareLoc(key);
        try
        {
            loc.SetLanguage("en");
            Assert.Equal(Expected(), prompt.Text);
            loc.SetLanguage("de");
            Assert.Equal(Expected(), prompt.Text);
        }
        finally { loc.SetLanguage(language); }
    });

    // WPF RefreshBrowserLoadingText (MainWindow.xaml.cs:2813-2823): the resting prompt names the site, the selected
    // BambiCloud radio first, then the mod's own site name, else HypnoTube; never the XAML's "Click to load browser".
    [Fact]
    public Task RestingPromptNamesTheSiteAsWpf() => Run((shell, page, host, mod) =>
    {
        host.ScriptInvoker = _ => Task.FromResult<string?>(null); // an available, not-yet-loaded engine
        var prompt = page.FindControl<TextBlock>("BrowserLoadingText")!;
        var language = LocalizationManager.Instance.CurrentLanguage;
        try
        {
            LocalizationManager.Instance.SetLanguage("en");
            page.SyncBrowserPrompt();
            Assert.Equal("Click to connect to HypnoTube", prompt.Text);
            if (System.IO.Directory.Exists("C:/Projects"))
            {
                // Proof still of the Home browser card (lane z32).
                System.IO.Directory.CreateDirectory("C:/Projects/ccp-p9-proof/z32");
                // Unfold the browser so the slot (and the prompt standing in it) is on screen.
                page.FindControl<Button>("BtnFoldBrowser")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                for (var i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
                page.SyncBrowserPrompt();
                Dispatcher.UIThread.RunJobs();
                using var frame = shell.CaptureRenderedFrame();
                frame?.Save("C:/Projects/ccp-p9-proof/z32/browser-prompt-hypnotube.png");
            }
            mod.SiteName = "Velvet Tube";
            page.SyncBrowserPrompt();
            Assert.Equal("Click to connect to Velvet Tube", prompt.Text);
            page.FindControl<RadioButton>("RbBambiCloud")!.IsChecked = true;
            page.SyncBrowserPrompt();
            Assert.Equal("Click to connect to BambiCloud", prompt.Text);
        }
        finally { LocalizationManager.Instance.SetLanguage(language); }
    });

    [Fact]
    public Task OfflineRoundTripBeforeFirstLoadRestoresTheLoadPrompt() => Run((shell, page, host, mod) =>
    {
        host.ScriptInvoker = _ => Task.FromResult<string?>(null); // an available, not-yet-loaded engine
        page.SyncBrowserPrompt();
        var prompt = page.FindControl<TextBlock>("BrowserLoadingText")!;
        Assert.True(prompt.IsVisible);
        CoreSettings.Current.OfflineMode = true;
        shell.SyncOfflineModeState();
        CoreSettings.Current.OfflineMode = false;
        shell.SyncOfflineModeState();
        Assert.Null(host.Source);
        Assert.True(prompt.IsVisible);
        Assert.False(host.IsVisible);
        Assert.Equal(IconText.BareLoc("label_click_to_connect_to_0", "HypnoTube"), prompt.Text);
        page.OnBrowserPromptClick();
        Assert.Equal(mod.DefaultUrl, host.Source!.AbsoluteUri);
    });

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public Task CrashShowsPromptAndNavigationRestoresHost(int action) => Run((shell, page, host, mod) =>
    {
        host.NativeViewFactory = () => new NativeWebView();
        Assert.True(host.RecreateNativeView());
        var failedView = host.NativeView;
        page.OnBrowserPromptClick();
        host.OnBrowserProcessFailed();
        var prompt = page.FindControl<TextBlock>("BrowserLoadingText")!;
        var status = page.FindControl<TextBlock>("TxtBrowserStatus")!;
        Assert.True(prompt.IsVisible);
        Assert.Equal(IconText.BareLoc("label_browser_crashed_restart"), prompt.Text);
        Assert.Equal(IconText.BareLoc("label_disconnected"), IconText.Bare(status.Text));
        // WPF MainWindow.Browser.cs:193-194: the crash line reads "Disconnected" in (230,80,80), not the failure red
        Assert.Contains("SettingsTab.TxtBrowserStatus.Foreground = new SolidColorBrush(Color.FromRgb(230, 80, 80));", WpfMotionParityTests.Wpf("MainWindow/MainWindow.Browser.cs"));
        Assert.Equal(global::Avalonia.Media.Color.FromRgb(230, 80, 80), ((global::Avalonia.Media.ISolidColorBrush)status.Foreground!).Color);
        Assert.False(host.IsVisible);
        Dispatcher.UIThread.RunJobs();
        using var frame = shell.CaptureRenderedFrame();
        Assert.NotNull(frame);
        Assert.DoesNotContain("label_", prompt.Text!);
        var requests = host.NavigationRequests;
        if (action == 0) shell.BrowserSiteToggle_Click(page, new global::Avalonia.Interactivity.RoutedEventArgs());
        else if (action == 1) shell.BtnReloadBrowser_Click(page, new global::Avalonia.Interactivity.RoutedEventArgs());
        else shell.NavigateToUrlInBrowser("https://hypnotube.com/test");
        Assert.Equal(requests + 1, host.NavigationRequests);
        Assert.NotNull(host.NativeView);
        Assert.NotSame(failedView, host.NativeView);
        Assert.True(host.IsVisible);
        Assert.False(prompt.IsVisible);
    });

    [Fact]
    public Task FailedReplacementKeepsCrashPromptAndCanRetry() => Run((shell, page, host, mod) =>
    {
        host.NativeViewFactory = () => new NativeWebView();
        Assert.True(host.RecreateNativeView());
        page.OnBrowserPromptClick();
        host.OnBrowserProcessFailed();
        var requests = host.NavigationRequests;
        host.NativeViewFactory = () => throw new InvalidOperationException("test creation failure");
        shell.BtnReloadBrowser_Click(page, new global::Avalonia.Interactivity.RoutedEventArgs());
        var prompt = page.FindControl<TextBlock>("BrowserLoadingText")!;
        Assert.Null(host.NativeView);
        Assert.Equal(requests, host.NavigationRequests);
        Assert.True(prompt.IsVisible);
        Assert.Equal(IconText.BareLoc("label_browser_crashed_restart"), prompt.Text);
        Assert.False(host.IsVisible);
        host.NativeViewFactory = () => new NativeWebView();
        shell.BtnReloadBrowser_Click(page, new global::Avalonia.Interactivity.RoutedEventArgs());
        Assert.NotNull(host.NativeView);
        Assert.Equal(requests + 1, host.NavigationRequests);
        Assert.True(host.IsVisible);
        host.OnBrowserProcessFailed();
        Assert.True(prompt.IsVisible); // the card remains subscribed after replacement
    });

    [Fact]
    public Task RetryLoadsOnReplacementAdapter() => Run((shell, page, host, mod) =>
    {
        host.NativeViewFactory = () => new NativeWebView();
        var failures = new System.Collections.Generic.List<Action>();
        var disposed = 0;
        host.FailureWatchFactory = (_, failed) => { failures.Add(failed); return new Watch(() => disposed++); };
        Assert.True(host.RecreateNativeView());
        var oldView = host.NativeView!;
        var oldAdapter = new WebHostPanicAdapterTests.Adapter();
        WebHostPanicAdapterTests.BindControl(oldView, () => oldAdapter.Proxy);
        WebHostPanicAdapterTests.NativeEvent(oldView, "ControlHostImplOnAdapterCreated", oldAdapter.Proxy);
        host.NewScrolllerEngine()(true);
        var initial = new Uri("http://127.0.0.1:5555/initial");
        host.Navigate(initial);
        Assert.Equal(initial, oldAdapter.Current);
        Assert.Single(failures);
        failures[0]();

        var retry = new Uri("http://127.0.0.1:5555/retry");
        Assert.True(shell.NavigateToUrlInBrowser(retry.AbsoluteUri));
        var newView = host.NativeView!;
        Assert.NotSame(oldView, newView);
        var newAdapter = new WebHostPanicAdapterTests.Adapter();
        WebHostPanicAdapterTests.BindControl(newView, () => newAdapter.Proxy);
        WebHostPanicAdapterTests.NativeEvent(newView, "ControlHostImplOnAdapterCreated", newAdapter.Proxy);
        host.NewScrolllerEngine()(true);
        Assert.Equal(initial, oldAdapter.Current);
        Assert.Equal(retry, newAdapter.Current);
        Assert.Equal(1, disposed);
        Assert.Equal(2, failures.Count);
        failures[0](); // a stale callback cannot fail the replacement
        Assert.True(host.IsVisible);
        failures[1]();
        Assert.False(host.IsVisible);
    });

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public Task StartupTimeoutShowsRetryAndRebuilds(int action) => Run((shell, page, host, mod) =>
    {
        host.NativeViewFactory = () => new NativeWebView();
        var timeouts = new System.Collections.Generic.List<Action>();
        host.StartupWatchScheduler = timeout => timeouts.Add(timeout);
        host.FailureWatchFactory = (_, _) => new Watch(() => { });
        Assert.True(host.RecreateNativeView());
        var oldView = host.NativeView!;
        var oldAdapter = new WebHostPanicAdapterTests.Adapter();
        WebHostPanicAdapterTests.BindControl(oldView, () => oldAdapter.Proxy);
        Assert.True(shell.NavigateToUrlInBrowser("http://127.0.0.1:5555/initial"));
        Assert.Single(timeouts);
        timeouts[0]();
        var prompt = page.FindControl<TextBlock>("BrowserLoadingText")!;
        var status = page.FindControl<TextBlock>("TxtBrowserStatus")!;
        Assert.False(host.HasEngine);
        Assert.False(host.IsVisible);
        Assert.True(prompt.IsVisible);
        Assert.Equal(IconText.BareLoc("label_browser_start_failed_retry"), prompt.Text);
        Assert.Equal(IconText.BareLoc("label_error_2"), IconText.Bare(status.Text));
        WebHostPanicAdapterTests.NativeEvent(oldView, "ControlHostImplOnAdapterCreated", oldAdapter.Proxy);
        Assert.Null(host.ScrolllerGate);
        Assert.False(host.HasEngine);
        Assert.True(prompt.IsVisible);

        if (action == 0) shell.BrowserSiteToggle_Click(page, new global::Avalonia.Interactivity.RoutedEventArgs());
        else if (action == 1) shell.BtnReloadBrowser_Click(page, new global::Avalonia.Interactivity.RoutedEventArgs());
        else if (action == 2) Assert.True(shell.NavigateToUrlInBrowser("http://127.0.0.1:5555/retry"));
        else page.OnBrowserPromptClick();
        var newView = host.NativeView!;
        Assert.NotSame(oldView, newView);
        Assert.True(host.IsVisible);
        var requested = host.Source;
        Assert.NotNull(requested);
        var newAdapter = new WebHostPanicAdapterTests.Adapter();
        WebHostPanicAdapterTests.BindControl(newView, () => newAdapter.Proxy);
        WebHostPanicAdapterTests.NativeEvent(newView, "ControlHostImplOnAdapterCreated", newAdapter.Proxy);
        host.NewScrolllerEngine()(true);
        if (action == 2) Assert.Equal(requested, newAdapter.Current);
        else Assert.Null(newAdapter.Current); // the test sandbox refuses public site URLs
        WebHostPanicAdapterTests.NativeEvent(oldView, "ControlHostImplOnAdapterCreated", oldAdapter.Proxy);
        timeouts[0]();
        Assert.True(host.HasEngine);
        Assert.True(host.IsVisible);
        if (action == 2) Assert.Equal(requested, newAdapter.Current);
        else Assert.Null(newAdapter.Current);
    });

    [Fact]
    public Task StartupTimeoutFailsAdapterWithoutCore() => Run((shell, page, host, mod) =>
    {
        host.NativeViewFactory = () => new NativeWebView();
        Action? timeout = null;
        host.StartupWatchScheduler = callback => timeout = callback;
        host.StartupReadyProbe = _ => false;
        host.FailureWatchFactory = (_, _) => new Watch(() => { });
        Assert.True(host.RecreateNativeView());
        Assert.True(shell.NavigateToUrlInBrowser("http://127.0.0.1:5555/initial"));
        var adapter = new WebHostPanicAdapterTests.Adapter();
        WebHostPanicAdapterTests.BindControl(host.NativeView!, () => adapter.Proxy);
        WebHostPanicAdapterTests.NativeEvent(host.NativeView!, "ControlHostImplOnAdapterCreated", adapter.Proxy);
        Assert.NotNull(timeout);
        timeout!();
        Assert.False(host.HasEngine);
        Assert.Equal(IconText.BareLoc("label_browser_start_failed_retry"), page.FindControl<TextBlock>("BrowserLoadingText")!.Text);
    });

    [Fact]
    public Task StartupTimeoutDoesNotFailReadyAdapter() => Run((shell, page, host, mod) =>
    {
        host.NativeViewFactory = () => new NativeWebView();
        Action? timeout = null;
        host.StartupWatchScheduler = callback => timeout = callback;
        host.FailureWatchFactory = (_, _) => new Watch(() => { });
        host.StartupReadyProbe = _ => true;
        Assert.True(host.RecreateNativeView());
        Assert.True(shell.NavigateToUrlInBrowser("http://127.0.0.1:5555/initial"));
        var adapter = new WebHostPanicAdapterTests.Adapter();
        WebHostPanicAdapterTests.BindControl(host.NativeView!, () => adapter.Proxy);
        WebHostPanicAdapterTests.NativeEvent(host.NativeView!, "ControlHostImplOnAdapterCreated", adapter.Proxy);
        Assert.NotNull(timeout);
        timeout!();
        Assert.True(host.HasEngine);
        Assert.True(host.IsVisible);
    });

    [Fact]
    public Task ReattachedBrowserWithoutAdapterShowsFailureAndRetries() => Run((shell, page, host, mod) =>
    {
        host.NativeViewFactory = () => new NativeWebView();
        var timeouts = new System.Collections.Generic.List<Action>();
        host.StartupWatchScheduler = timeout => timeouts.Add(timeout);
        host.StartupReadyProbe = _ => true;
        host.FailureWatchFactory = (_, _) => new Watch(() => { });
        Assert.True(host.RecreateNativeView());
        var native = host.NativeView!;
        var first = new WebHostPanicAdapterTests.Adapter();
        WebHostPanicAdapterTests.BindControl(native, () => first.Proxy);
        Assert.True(shell.NavigateToUrlInBrowser("http://127.0.0.1:5555/first"));
        WebHostPanicAdapterTests.NativeEvent(native, "ControlHostImplOnAdapterCreated", first.Proxy);
        Assert.Single(timeouts);
        var container = Assert.IsAssignableFrom<Panel>(host.Parent);
        container.Children.Remove(host);
        var window = new Window { Content = host };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.True(native.IsAttachedToVisualTree());
            var slot = Assert.IsAssignableFrom<Panel>(native.Parent);
            CoreSettings.Current.OfflineMode = true;
            WebHostPanicAdapterTests.NativeEvent(native, "ControlHostImplOnAdapterDeinitialized", first.Proxy);
            slot.Children.Remove(native);
            host.StartupReadyProbe = _ => false;
            slot.Children.Add(native);
            WebHostPanicAdapterTests.NativeEvent(native, "ControlHostImplOnAdapterCreated", first.Proxy);
            Assert.Single(timeouts); // no startup failure while offline
            CoreSettings.Current.OfflineMode = false;
            host.Source = new Uri("http://127.0.0.1:5555/first"); // offline canceled the held request
            WebHostPanicAdapterTests.NativeEvent(native, "ControlHostImplOnAdapterDeinitialized", first.Proxy);
            slot.Children.Remove(native);
            slot.Children.Add(native);
            Assert.Equal(2, timeouts.Count);
            timeouts[0](); // stale timer from the detached adapter
            Assert.True(host.HasEngine);
            timeouts[1](); // replacement never reports AdapterCreated
            Assert.False(host.HasEngine);
            Assert.Equal(IconText.BareLoc("label_browser_start_failed_retry"), page.FindControl<TextBlock>("BrowserLoadingText")!.Text);
            var retry = new Uri("http://127.0.0.1:5555/retry");
            Assert.True(shell.NavigateToUrlInBrowser(retry.AbsoluteUri));
            var replacement = host.NativeView!;
            Assert.NotSame(native, replacement);
            var adapter = new WebHostPanicAdapterTests.Adapter();
            WebHostPanicAdapterTests.BindControl(replacement, () => adapter.Proxy);
            WebHostPanicAdapterTests.NativeEvent(replacement, "ControlHostImplOnAdapterCreated", adapter.Proxy);
            host.NewScrolllerEngine()(true);
            Assert.Equal(retry, adapter.Current);
        }
        finally
        {
            CoreSettings.Current.OfflineMode = false;
            window.Content = null;
            window.Close();
            container.Children.Add(host);
        }
    });

    [Fact]
    public Task FirstCompanionLinkStartsWatchAndNextLinkRetries() => RunAsync(async (shell, page, host, mod) =>
    {
        host.NativeViewFactory = () => new NativeWebView();
        var timeouts = new System.Collections.Generic.List<Action>();
        host.StartupWatchScheduler = timeout => timeouts.Add(timeout);
        host.FailureWatchFactory = (_, _) => new Watch(() => { });
        Assert.True(host.RecreateNativeView());
        var old = host.NativeView!;
        var pending = shell.NavigateCompanionUrlAsync("http://127.0.0.1:5555/first");
        Assert.False(pending.IsCompleted);
        Assert.Single(timeouts);
        timeouts[0]();
        Assert.Null(await pending); // startup failure must not launch an external browser
        Assert.False(host.HasEngine);
        Assert.Equal(IconText.BareLoc("label_browser_start_failed_retry"), page.FindControl<TextBlock>("BrowserLoadingText")!.Text);
        var retry = new Uri("http://127.0.0.1:5555/retry");
        var next = shell.NavigateCompanionUrlAsync(retry.AbsoluteUri);
        var replacement = host.NativeView!;
        Assert.NotSame(old, replacement);
        var adapter = new WebHostPanicAdapterTests.Adapter();
        WebHostPanicAdapterTests.BindControl(replacement, () => adapter.Proxy);
        WebHostPanicAdapterTests.NativeEvent(replacement, "ControlHostImplOnAdapterCreated", adapter.Proxy);
        host.NewScrolllerEngine()(true);
        Assert.True(await next);
        Assert.Equal(retry, adapter.Current);
    });

    [Fact]
    public Task CompanionGateDeadlineReportsStartupFailure() => RunAsync(async (shell, page, host, mod) =>
    {
        host.NativeViewFactory = () => new NativeWebView();
        host.StartupWatchScheduler = _ => { }; // delay the dispatcher watchdog past the gate deadline
        Assert.True(host.RecreateNativeView());
        var pending = shell.NavigateCompanionUrlAsync("http://127.0.0.1:5555/first");
        Assert.Null(await pending.WaitAsync(TimeSpan.FromSeconds(25)));
        Assert.False(host.HasEngine);
        Assert.Equal(IconText.BareLoc("label_browser_start_failed_retry"), page.FindControl<TextBlock>("BrowserLoadingText")!.Text);
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public Task OfflineCancelsStartupWatchAndOnlineRearmsIt(bool deadlineBeforeUiSync, bool gateBlocksReload) => Run((shell, page, host, mod) =>
    {
        host.NativeViewFactory = () => new NativeWebView();
        var timeouts = new System.Collections.Generic.List<Action>();
        host.StartupWatchScheduler = callback => timeouts.Add(callback);
        Assert.True(host.RecreateNativeView());
        if (gateBlocksReload) host.NewScrolllerEngine()(false);
        Assert.True(shell.NavigateToUrlInBrowser("http://127.0.0.1:5555/first"));
        Assert.Single(timeouts);
        var prompt = page.FindControl<TextBlock>("BrowserLoadingText")!;
        var status = page.FindControl<TextBlock>("TxtBrowserStatus")!;
        CoreSettings.Current.OfflineMode = true;
        if (deadlineBeforeUiSync) timeouts[0]();
        shell.SyncOfflineModeState();
        Assert.Single(timeouts); // parking on about:blank must not start another watch
        timeouts[0]();
        Assert.True(host.HasEngine);
        Assert.True(prompt.IsVisible);
        Assert.Equal(IconText.BareLoc("label_browser_disabled_in_offline_mode"), prompt.Text);
        Assert.Equal("Offline", IconText.Bare(status.Text).Trim());

        CoreSettings.Current.OfflineMode = false;
        shell.SyncOfflineModeState();
        Assert.Equal(2, timeouts.Count); // the restored page is still waiting for an engine
        timeouts[0](); // a pre-offline deadline cannot fail the new attempt
        Assert.True(host.HasEngine);
        timeouts[1]();
        Assert.False(host.HasEngine);
        Assert.Equal(IconText.BareLoc("label_browser_start_failed_retry"), prompt.Text);
        Assert.Equal(IconText.BareLoc("label_error_2"), IconText.Bare(status.Text));
    });

    [Fact]
    public Task OfflineCancelsPendingCompanionStartupWithoutRearmingAnIdleBrowser() => RunAsync(async (shell, page, host, mod) =>
    {
        host.NativeViewFactory = () => new NativeWebView();
        var timeouts = new System.Collections.Generic.List<Action>();
        host.StartupWatchScheduler = callback => timeouts.Add(callback);
        Assert.True(host.RecreateNativeView());
        var pending = shell.NavigateCompanionUrlAsync("http://127.0.0.1:5555/first");
        Assert.False(pending.IsCompleted);
        Assert.Single(timeouts);
        CoreSettings.Current.OfflineMode = true;
        shell.SyncOfflineModeState();
        Assert.Null(await pending);
        timeouts[0]();
        Assert.True(host.HasEngine);
        Assert.Equal(IconText.BareLoc("label_browser_disabled_in_offline_mode"), page.FindControl<TextBlock>("BrowserLoadingText")!.Text);
        Assert.Equal("Offline", IconText.Bare(page.FindControl<TextBlock>("TxtBrowserStatus")!.Text).Trim());
        CoreSettings.Current.OfflineMode = false;
        shell.SyncOfflineModeState();
        Assert.Single(timeouts); // no page or companion request remains
        Assert.True(shell.NavigateToUrlInBrowser("http://127.0.0.1:5555/retry"));
        Assert.Equal(2, timeouts.Count);
        timeouts[1]();
        Assert.False(host.HasEngine);
    });

    [Fact]
    public Task OfflineFlagAtCompanionGateDeadlineCancelsWait() => RunAsync(async (shell, page, host, mod) =>
    {
        host.NativeViewFactory = () => new NativeWebView();
        host.StartupWatchScheduler = _ => { }; // let the companion gate deadline run first
        Assert.True(host.RecreateNativeView());
        var pending = shell.NavigateCompanionUrlAsync("http://127.0.0.1:5555/first");
        CoreSettings.Current.OfflineMode = true; // shell has not applied the flag yet
        Assert.Null(await pending.WaitAsync(TimeSpan.FromSeconds(25)));
        shell.SyncOfflineModeState();
        Assert.True(host.HasEngine);
        Assert.Equal(IconText.BareLoc("label_browser_disabled_in_offline_mode"), page.FindControl<TextBlock>("BrowserLoadingText")!.Text);
        Assert.Equal("Offline", IconText.Bare(page.FindControl<TextBlock>("TxtBrowserStatus")!.Text).Trim());
    });

    [Fact]
    public Task OfflineAdapterThatBecomesReadyDoesNotRestartTheWatch() => Run((shell, page, host, mod) =>
    {
        host.NativeViewFactory = () => new NativeWebView();
        var timeouts = new System.Collections.Generic.List<Action>();
        host.StartupWatchScheduler = callback => timeouts.Add(callback);
        host.StartupReadyProbe = _ => true;
        host.FailureWatchFactory = (_, _) => new Watch(() => { });
        Assert.True(host.RecreateNativeView());
        Assert.True(shell.NavigateToUrlInBrowser("http://127.0.0.1:5555/first"));
        Assert.Single(timeouts);
        CoreSettings.Current.OfflineMode = true;
        shell.SyncOfflineModeState();
        var adapter = new WebHostPanicAdapterTests.Adapter();
        WebHostPanicAdapterTests.BindControl(host.NativeView!, () => adapter.Proxy);
        WebHostPanicAdapterTests.NativeEvent(host.NativeView!, "ControlHostImplOnAdapterCreated", adapter.Proxy);
        CoreSettings.Current.OfflineMode = false;
        shell.SyncOfflineModeState();
        Assert.Single(timeouts);
        timeouts[0]();
        Assert.True(host.HasEngine);
    });

    [Fact]
    public Task OfflineCanceledPageDoesNotRestartTheWatch() => Run((shell, page, host, mod) =>
    {
        host.NativeViewFactory = () => new NativeWebView();
        var timeouts = new System.Collections.Generic.List<Action>();
        host.StartupWatchScheduler = callback => timeouts.Add(callback);
        Assert.True(host.RecreateNativeView());
        Assert.True(shell.NavigateToUrlInBrowser("http://127.0.0.1:5555/first"));
        Assert.Single(timeouts);
        CoreSettings.Current.OfflineMode = true;
        shell.SyncOfflineModeState();
        host.CancelHeldNavigation(); // a gate report may cancel the held page while offline
        Assert.Null(host.Source);
        CoreSettings.Current.OfflineMode = false;
        shell.SyncOfflineModeState();
        Assert.Single(timeouts);
        timeouts[0]();
        Assert.True(host.HasEngine);
        Assert.Equal(IconText.BareLoc("label_click_to_connect_to_0", "HypnoTube"), page.FindControl<TextBlock>("BrowserLoadingText")!.Text);
    });

    private sealed class Watch(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }

}
