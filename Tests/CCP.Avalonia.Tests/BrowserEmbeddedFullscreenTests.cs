using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF MainWindow.Browser.cs:2816-2848, 2995-3136: page fullscreen from the embedded Home browser moves the
/// page into a borderless topmost window, runs it at 100 % zoom, never clones the displays but shows a live copy on
/// every other "Show content on" screen (WPF :3090-3141, #1639), and every exit (page, Esc, close, panic, engine
/// stop) puts all of it back.</summary>
public sealed class BrowserEmbeddedFullscreenTests
{
    private sealed class FakeTopology : IDisplayTopology
    {
        public int ActiveScreenCount => 2;
        public List<bool> Calls { get; } = new();
        public int Apply(bool clone) { Calls.Add(clone); return 0; }
    }

    private sealed class FakeThumb : IDisposable
    {
        public bool Disposed;
        public void Dispose() => Disposed = true;
    }

    // Copies need a DWM thumbnail; headless has none, so the tests hand one out and record it.
    private static readonly List<FakeThumb> Thumbs = new();

    private static Screen MakeScreen(int x, bool primary)
    {
        var screen = (Screen)Activator.CreateInstance(typeof(PlatformScreen),
            new object[] { new PlatformHandle(new IntPtr(x + 1), "headless-test") })!;
        var bounds = new PixelRect(x, 0, 1920, 1080);
        typeof(Screen).GetProperty(nameof(Screen.Bounds))!.SetValue(screen, bounds);
        typeof(Screen).GetProperty(nameof(Screen.WorkingArea))!.SetValue(screen, bounds);
        typeof(Screen).GetProperty(nameof(Screen.IsPrimary))!.SetValue(screen, primary);
        return screen;
    }

    private static Task WithShell(bool dualMonitor, Action<MainShellWindow, SettingsTabView, WebHost, FakeTopology> check) =>
        AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<ConditioningControlPanel.Avalonia.App>().UseSkia().WithInterFont()
                    .With(AppFonts.Options(systemEmoji: false))
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var s = CoreSettings.Current;
            var old = (s.OfflineMode, s.DualMonitorEnabled, s.GlobalTargetMonitor, ScreenList.QueryOverride, ScreenMirrorHead.Override,
                MainShellWindow.BrowserCopyThumbnail);
            Thumbs.Clear();
            MainShellWindow.BrowserCopyThumbnail = (_, _) => { var t = new FakeThumb(); Thumbs.Add(t); return t; };
            s.OfflineMode = false;
            s.DualMonitorEnabled = dualMonitor;
            s.GlobalTargetMonitor = ConditioningControlPanel.Services.UI.MonitorTarget.FollowGlobal;
            var screens = new[] { MakeScreen(0, true), MakeScreen(1920, false) };
            ScreenList.QueryOverride = _ => screens;
            var topo = new FakeTopology();
            ScreenMirrorHead.Override = new DisplayMirror(topo);
            var shell = new MainShellWindow();
            try
            {
                shell.Show();
                shell.ShowTab("settings");
                Dispatcher.UIThread.RunJobs();
                var page = shell.Named<SettingsTabView>("SettingsTab")!;
                var host = page.FindControl<WebHost>("BrowserWebHost")!;
                host.ScriptInvoker = _ => Task.FromResult<string?>(null);
                host.NavigationInvoker = _ => true;
                host.Navigate(new Uri("https://127.0.0.1/video/example-123.html"));
                page.SyncBrowserPrompt();
                check(shell, page, host, topo);
            }
            finally
            {
                shell.Close();
                Dispatcher.UIThread.RunJobs();
                (s.OfflineMode, s.DualMonitorEnabled, s.GlobalTargetMonitor, ScreenList.QueryOverride, ScreenMirrorHead.Override,
                    MainShellWindow.BrowserCopyThumbnail) = old;
            }
            return Task.CompletedTask;
        });

    private static void DrainFs() => Dispatcher.UIThread.RunJobs(DispatcherPriority.Normal);

    private static void AssertBackInCard(MainShellWindow shell, SettingsTabView page, WebHost host, Window window)
    {
        Assert.Null(shell.BrowserTakeoverWindow);
        Assert.Contains(host, page.BrowserContainer.Children);
        Assert.Null(window.Content);
        Assert.False(window.IsVisible);
        Assert.False(window.Topmost);
        Assert.True(host.IsVisible);
        Assert.False(page.FindControl<TextBlock>("BrowserLoadingText")!.IsVisible);
    }

    [Fact]
    public Task EmbeddedPageFullscreenTakesTheScreenAtFullZoomAndPageExitReturnsIt() => WithShell(false, (shell, page, host, topo) =>
    {
        host.SetBrowserZoom(0.5);
        host.OnNativeFullscreenEntered();
        DrainFs();
        var window = shell.BrowserTakeoverWindow!;
        Assert.Null(shell.BrowserPopoutWindow);
        Assert.Same(host, window.Content);
        Assert.True(window.IsVisible);
        Assert.Equal(WindowState.FullScreen, window.WindowState);
        Assert.Equal(WindowDecorations.None, window.WindowDecorations);
        Assert.True(window.Topmost);
        Assert.False(window.ShowInTaskbar);
        Assert.DoesNotContain(host, page.BrowserContainer.Children);
        Assert.True(page.FindControl<TextBlock>("BrowserLoadingText")!.IsVisible);
        Assert.Equal(1.0, host.BrowserZoom);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(topo.Calls);   // one screen picked: never cloned
        Assert.Empty(shell.BrowserFullscreenCopies);   // and no copy (WPF BrowserFullscreenMirrorRule: two screens or more)

        // The pop-out button and the card prompt focus the fullscreen window instead of popping out.
        page.FindControl<Button>("BtnPopOutBrowser")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Null(shell.BrowserPopoutWindow);
        Assert.Same(window, shell.BrowserTakeoverWindow);

        host.OnWebMessage("ccp_browser_fullscreen_off");
        DrainFs();
        AssertBackInCard(shell, page, host, window);
        Assert.Equal(0.5, host.BrowserZoom);
    });

    [Fact]
    public Task EscapeAndClosingTheWindowBothReturnThePage() => WithShell(false, (shell, page, host, _) =>
    {
        host.OnNativeFullscreenEntered();
        DrainFs();
        var window = shell.BrowserTakeoverWindow!;
        window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        AssertBackInCard(shell, page, host, window);

        host.OnNativeFullscreenEntered();
        DrainFs();
        var second = shell.BrowserTakeoverWindow!;
        Assert.NotSame(window, second);
        second.Close();
        AssertBackInCard(shell, page, host, second);
    });

    private static Window SingleCopyOnTheSecondScreen(MainShellWindow shell, Window host)
    {
        Dispatcher.UIThread.RunJobs();
        var copy = Assert.Single(shell.BrowserFullscreenCopies);
        Assert.Equal(1920, copy.Position.X);
        Assert.Same(host, copy.Owner);
        Assert.True(copy.IsVisible);
        Assert.False(copy.ShowActivated);
        Assert.False(copy.ShowInTaskbar);
        Assert.Equal(host.Topmost, copy.Topmost);
        Assert.False(Assert.Single(Thumbs).Disposed);
        return copy;
    }

    private static void AssertCopiesClosed(MainShellWindow shell, Window copy)
    {
        Assert.Empty(shell.BrowserFullscreenCopies);
        Assert.False(copy.IsVisible);
        Assert.All(Thumbs, t => Assert.True(t.Disposed));
    }

    [Fact]
    public Task TwoContentScreensGetALiveCopyInsteadOfADisplayClone() => WithShell(true, (shell, page, host, topo) =>
    {
        host.OnNativeFullscreenEntered();
        DrainFs();
        var window = shell.BrowserTakeoverWindow!;
        Assert.Empty(shell.BrowserFullscreenCopies);   // queued after the switch, never inside it (WPF :3101)
        var copy = SingleCopyOnTheSecondScreen(shell, window);
        host.OnNativeFullscreenExited();
        DrainFs();
        AssertCopiesClosed(shell, copy);
        Assert.Empty(topo.Calls);
        AssertBackInCard(shell, page, host, window);
    });

    // ccp-bugs #2037: videos on one monitor, "Show content on" all: the browser video still covered both screens.
    [Theory]
    [InlineData(-2, 0, 0, 0)]
    [InlineData(-2, 1, 1920, 0)]
    [InlineData(-2, 5, 0, 1)]     // an unplugged monitor follows "Show content on" again
    [InlineData(-2, -1, 0, 1)]    // no pick
    [InlineData(0, 1, 0, 0)]      // content on one screen only: the video stays with it (#1720)
    [InlineData(0, -2, 0, 0)]
    public Task APickedVideoMonitorKeepsTheBrowserVideoOnThatScreen(int content, int videoMonitor, int expectedX, int copies) => WithShell(true, (shell, page, host, _) =>
    {
        var s = CoreSettings.Current;
        var old = s.VideoTargetMonitor;
        try
        {
            s.GlobalTargetMonitor = content;
            s.VideoTargetMonitor = videoMonitor;
            host.OnNativeFullscreenEntered();
            DrainFs();
            Assert.Equal(expectedX, shell.BrowserTakeoverWindow!.Position.X / 1920 * 1920);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(copies, shell.BrowserFullscreenCopies.Count);
            host.OnNativeFullscreenExited();
            DrainFs();
        }
        finally { s.VideoTargetMonitor = old; }
    });

    [Fact]
    public Task ACopyIsSkippedWhenItsThumbnailIsRefusedAndAnExitBeforeTheQueueStandsItDown() => WithShell(true, (shell, page, host, _) =>
    {
        MainShellWindow.BrowserCopyThumbnail = (_, _) => null;
        host.OnNativeFullscreenEntered();
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(shell.BrowserFullscreenCopies);   // a black screen is worse than no copy (WPF :93)
        host.OnNativeFullscreenExited();
        DrainFs();

        int asked = 0;
        MainShellWindow.BrowserCopyThumbnail = (_, _) => { asked++; return new FakeThumb(); };
        host.OnNativeFullscreenEntered();
        DrainFs();
        host.OnNativeFullscreenExited();
        DrainFs();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, asked);
        Assert.Empty(shell.BrowserFullscreenCopies);
    });

    [Fact]
    public Task WithoutAThumbnailSourceNoCopyWindowOpensAtAll() => WithShell(true, (shell, page, host, _) =>
    {
        // Off Windows (no DWM) a copy window was shown and closed again at once: a black flash on Linux.
        MainShellWindow.BrowserCopyThumbnail = null;
        int opened = 0;
        using var hook = Window.WindowOpenedEvent.AddClassHandler<Window>((w, _) => { if (w.Title == "Fullscreen copy") opened++; });
        host.OnNativeFullscreenEntered();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, opened);
        Assert.Empty(shell.BrowserFullscreenCopies);
        host.OnNativeFullscreenExited();
        DrainFs();
    });

    [Fact]
    public Task DoubleClickingACopyLeavesFullscreen() => WithShell(true, (shell, page, host, _) =>
    {
        host.OnNativeFullscreenEntered();
        DrainFs();
        var window = shell.BrowserTakeoverWindow!;
        var copy = SingleCopyOnTheSecondScreen(shell, window);
        copy.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent, null!));
        Dispatcher.UIThread.RunJobs();
        AssertCopiesClosed(shell, copy);
        AssertBackInCard(shell, page, host, window);
    });

    [Fact]
    public Task PopoutFullscreenAlsoSetsFullZoomAndCopies() => WithShell(true, (shell, page, host, topo) =>
    {
        host.SetBrowserZoom(0.75);
        page.FindControl<Button>("BtnPopOutBrowser")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var popout = shell.BrowserPopoutWindow!;
        host.OnNativeFullscreenEntered();
        DrainFs();
        Assert.Null(shell.BrowserTakeoverWindow);
        Assert.Equal(WindowState.FullScreen, popout.WindowState);
        Assert.Equal(1.0, host.BrowserZoom);
        var copy = SingleCopyOnTheSecondScreen(shell, popout);
        host.OnNativeFullscreenExited();
        DrainFs();
        Assert.Equal(0.75, host.BrowserZoom);
        AssertCopiesClosed(shell, copy);
        Assert.Empty(topo.Calls);
        Assert.Same(host, popout.Content);
    });

    [Fact]
    public Task PanicEndsEmbeddedFullscreenAndItsCopiesEvenUnderStrictLockAndLockdown() => WithShell(true, (shell, page, host, topo) =>
    {
        var strict = CoreSettings.Current.StrictLockEnabled;
        var previousLockdown = LockdownService.Current;
        using var lockdown = new LockdownService();
        try
        {
            CoreSettings.Current.StrictLockEnabled = true;
            LockdownService.Current = lockdown;
            lockdown.Activate(TimeSpan.FromMinutes(30));
            host.OnNativeFullscreenEntered();
            DrainFs();
            var window = shell.BrowserTakeoverWindow!;
            Assert.True(window.IsVisible);
            var copy = SingleCopyOnTheSecondScreen(shell, window);
            PanicSurfaces.StopAll("embedded browser fullscreen test", shell);
            AssertBackInCard(shell, page, host, window);
            AssertCopiesClosed(shell, copy);
            Assert.Empty(topo.Calls);
            Assert.True(lockdown.IsActive);
            Assert.True(CoreSettings.Current.StrictLockEnabled);
        }
        finally
        {
            lockdown.Deactivate();
            LockdownService.Current = previousLockdown;
            CoreSettings.Current.StrictLockEnabled = strict;
        }
    });

    [Fact]
    public Task PanicLeavesDisplayTopologyUntouched() => WithShell(true, (shell, page, host, topo) =>
    {
        host.OnNativeFullscreenEntered();
        DrainFs();
        var window = shell.BrowserTakeoverWindow!;
        PanicSurfaces.StopAll("browser fullscreen topology test", shell);
        AssertBackInCard(shell, page, host, window);
        Assert.Empty(topo.Calls);
    });

    [Fact]
    public Task EngineStopEndsEmbeddedFullscreen() => WithShell(false, (shell, page, host, _) =>
    {
        host.OnNativeFullscreenEntered();
        DrainFs();
        var window = shell.BrowserTakeoverWindow!;
        shell.OnEngineStopped();
        AssertBackInCard(shell, page, host, window);
    });

    // WPF RemoteBrowserStopRule.HideBrowser (Browser.cs:2821): the card refuses page fullscreen, except for the
    // controller's own video, which is meant to play over it.
    [Fact]
    public Task RemoteCardRefusesFullscreenUnlessTheControllersVideoIsPlaying() => WithShell(false, (shell, page, host, _) =>
    {
        var overlay = shell.Named<Border>("RemoteControlOverlay")!;
        overlay.IsVisible = true;
        try
        {
            host.OnNativeFullscreenEntered();
            DrainFs();
            Assert.Null(shell.BrowserTakeoverWindow);
            Assert.Contains(host, page.BrowserContainer.Children);

            Assert.Null(shell.PlayHypnotubeFromRemote("https://127.0.0.1/video/example-123.html"));
            host.OnNativeFullscreenEntered();
            DrainFs();
            var window = shell.BrowserTakeoverWindow!;
            Assert.Same(host, window.Content);
            Assert.Equal(WindowState.FullScreen, window.WindowState);

            // The controller's stop ends it within the same call.
            shell.StopBrowserVideoFromRemote();
            AssertBackInCard(shell, page, host, window);
        }
        finally { overlay.IsVisible = false; }
    });
    // WPF MainWindow.Browser.cs:906-916, 1199: a user exit releases the takeover and the video keeps playing.
    [Theory]
    [InlineData("dblclick")]
    [InlineData("escape")]
    [InlineData("page-escape")]
    [InlineData("close")]
    public Task WebKitDeniedTakeoverUsesFullscreenHostAndRestoresPageOnExit(string exit) => WithShell(false, (shell, page, host, _) =>
    {
        var media = ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared;
        try
        {
            media.ReplaceSession(ConditioningControlPanel.Services.Browser.BrowserMediaSession.MediaOwner.Autonomy, takeover: true);
            media.OnMediaPlaying(60);
            var scripts = new List<string>();
            host.TakeoverFullscreenFallbackOverride = true;
            host.ScriptInvoker = script => { scripts.Add(script); return Task.FromResult<string?>(script == WebHostTakeover.FullscreenFallbackScript ? "true" : null); };
            shell.TakeoverFocusForTest = _ => { };
            shell.TakeoverFocusDelay = () => Task.CompletedTask;
            shell.ArmTakeoverGestureRetry(host);
            shell.OnBrowserMediaMessage("{\"type\":\"fsAsk\"}");
            shell.OnBrowserMediaMessage("{\"type\":\"fsDenied\",\"activation\":false}");
            Dispatcher.UIThread.RunJobs();
            var window = shell.BrowserTakeoverWindow;
            Assert.NotNull(window);
            Assert.Single(scripts, s => s == WebHostTakeover.FullscreenFallbackScript);
            Assert.True(media.IsTakeover);
            if (exit == "dblclick") host.OnWebMessage("ccp_browser_fullscreen_off");
            // GameWindow.JustDrop.cs:157-160: the focused page relays Esc/F11 itself (TakeoverFullscreenFallback.test.mjs runs it).
            else if (exit == "page-escape")
            {
                Assert.Contains("'Escape'", WebHostTakeover.FullscreenFallbackScript);
                Assert.Contains("'F11'", WebHostTakeover.FullscreenFallbackScript);
                Assert.Contains("ccp_browser_fullscreen_off", WebHostTakeover.FullscreenFallbackScript);
                host.OnWebMessage("ccp_browser_fullscreen_off");
            }
            else if (exit == "escape") window!.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            else window!.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(shell.BrowserTakeoverWindow);
            Assert.Contains(host, page.BrowserContainer.Children);
            Assert.Contains(scripts, s => s.Contains("__ccpTakeoverFallbackExit"));
            Assert.False(media.IsTakeover);
            Assert.True(media.IsPlaying);
            Assert.Equal(ConditioningControlPanel.Services.Browser.BrowserMediaSession.MediaOwner.User, media.Owner);
        }
        finally { media.OnMediaStopped("test"); }
    });

    private const string TakeoverAsk = "{\"type\":\"fsAsk\"}";
    private const string TakeoverDenied = "{\"type\":\"fsDenied\",\"reason\":\"TypeError: not granted\",\"activation\":false}";
    private const string RecheckDenied = "{\"type\":\"fsDenied\",\"reason\":\"recheck TypeError: not granted\",\"activation\":false}";
    private const string NothingFullscreen = "{\"fs\":false,\"vw\":640,\"vh\":360,\"ww\":1920,\"wh\":1080,\"focus\":false,\"act\":false,\"stopped\":false}";

    private static void PumpUntil(Func<bool> done)
    {
        for (int i = 0; i < 400 && !done(); i++) { Dispatcher.UIThread.RunJobs(); System.Threading.Thread.Sleep(5); }
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Preview bug 8, owner's option A: on WebView2 (the gesture engine) the gesture re-check goes first,
    /// and when the page refuses it too, the host takes the screen with the same fallback WebKit uses; every exit
    /// that leaves the WebKit fallback leaves this one the same way, back into the card with the page restored.
    /// Lockdown's end stops the engine, which is the engine-stop row.</summary>
    [Theory]
    [InlineData("escape")]
    [InlineData("page-escape")]
    [InlineData("video-ended")]
    [InlineData("takeover-stop")]
    [InlineData("engine-stop")]
    [InlineData("panic")]
    public Task WebView2RefusedRecheckTakesTheHostFallbackAndEveryExitLeavesIt(string exit) => WithShell(false, (shell, page, host, _) =>
    {
        var media = ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared;
        try
        {
            media.ReplaceSession(ConditioningControlPanel.Services.Browser.BrowserMediaSession.MediaOwner.Autonomy, takeover: true);
            media.OnMediaPlaying(60);
            var scripts = new List<string>();
            int gestures = 0;
            host.FullscreenGestureInvoker = _ => { gestures++; return Task.CompletedTask; };
            host.ScriptInvoker = script => { scripts.Add(script); return Task.FromResult<string?>(script == WebHostTakeover.FullscreenFallbackScript ? "true" : null); };
            shell.TakeoverFocusForTest = _ => { };
            shell.TakeoverFocusDelay = () => Task.CompletedTask;
            shell.TakeoverReportSchedule = (_, _) => { };              // this row is about the re-check trigger
            shell.ArmTakeoverGestureRetry(host);
            shell.OnBrowserMediaMessage(TakeoverAsk);
            shell.OnBrowserMediaMessage(TakeoverDenied);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, gestures);                                     // the gesture goes first
            Assert.Null(shell.BrowserTakeoverWindow);
            Assert.DoesNotContain(WebHostTakeover.FullscreenFallbackScript, scripts);
            shell.OnBrowserMediaMessage(RecheckDenied);
            Dispatcher.UIThread.RunJobs();
            var window = shell.BrowserTakeoverWindow;
            Assert.NotNull(window);
            Assert.Single(scripts, s => s == WebHostTakeover.FullscreenFallbackScript);
            Assert.Equal(WindowState.FullScreen, window!.WindowState);
            shell.OnBrowserMediaMessage(RecheckDenied);                      // a second refusal never runs it again
            Dispatcher.UIThread.RunJobs();
            Assert.Single(scripts, s => s == WebHostTakeover.FullscreenFallbackScript);
            switch (exit)
            {
                case "escape": window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape }); break;
                case "page-escape": host.OnWebMessage("ccp_browser_fullscreen_off"); break;
                case "video-ended": shell.OnBrowserMediaMessage("{\"type\":\"fsExit\"}"); break;   // the page's 'ended' handler posts it
                case "takeover-stop": shell.EndWebVideoTakeover(); break;
                case "engine-stop": shell.OnEngineStopped(); break;
                default: PanicSurfaces.StopAll("webview2 fallback test", shell); break;
            }
            Dispatcher.UIThread.RunJobs();
            AssertBackInCard(shell, page, host, window);
            Assert.Contains(scripts, s => s.Contains("__ccpTakeoverFallbackExit"));
        }
        finally { media.OnMediaStopped("test"); }
    });

    /// <summary>Option A's second trigger: when the gesture re-check neither lands nor answers, the final-state probe
    /// finds nothing fullscreen and the host takes the fallback, once for the takeover even when refused again.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task WebView2ProbeFindingNothingFullscreenTakesTheFallbackOnce(bool pageAcceptsFallback) => WithShell(false, (shell, page, host, _) =>
    {
        var media = ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared;
        try
        {
            media.ReplaceSession(ConditioningControlPanel.Services.Browser.BrowserMediaSession.MediaOwner.Autonomy, takeover: true);
            media.OnMediaPlaying(60);
            var scripts = new List<string>();
            host.FullscreenGestureInvoker = _ => Task.CompletedTask;    // the re-check runs and nothing answers
            host.ScriptInvoker = script =>
            {
                lock (scripts) scripts.Add(script);
                return Task.FromResult<string?>(
                    script == ConditioningControlPanel.Services.Browser.TakeoverFullscreenRetry.StateProbeScript ? System.Text.Json.JsonSerializer.Serialize(NothingFullscreen)
                    : script == WebHostTakeover.FullscreenFallbackScript ? (pageAcceptsFallback ? "true" : "false") : null);
            };
            int Fallbacks() { lock (scripts) return scripts.Count(s => s == WebHostTakeover.FullscreenFallbackScript); }
            int Probes() { lock (scripts) return scripts.Count(s => s == ConditioningControlPanel.Services.Browser.TakeoverFullscreenRetry.StateProbeScript); }
            shell.TakeoverFocusForTest = _ => { };
            shell.TakeoverFocusDelay = () => Task.CompletedTask;
            shell.TakeoverReportSchedule = (run, _) => Dispatcher.UIThread.Post(run);
            shell.ArmTakeoverGestureRetry(host);
            shell.OnBrowserMediaMessage(TakeoverAsk);
            shell.OnBrowserMediaMessage(TakeoverDenied);
            PumpUntil(() => Fallbacks() > 0);
            Assert.Equal(1, Fallbacks());
            Assert.Equal(pageAcceptsFallback, shell.BrowserTakeoverWindow != null);
            shell.OnBrowserMediaMessage(TakeoverDenied);                     // a later refusal and its probe
            PumpUntil(() => Probes() >= 2);
            Assert.Equal(1, Fallbacks());
            if (pageAcceptsFallback)
            {
                var window = shell.BrowserTakeoverWindow!;
                PanicSurfaces.StopAll("webview2 probe fallback test", shell);
                Dispatcher.UIThread.RunJobs();
                AssertBackInCard(shell, page, host, window);
            }
        }
        finally { media.OnMediaStopped("test"); }
    });

    /// <summary>Option A never runs when the page's own fullscreen was granted: the re-check enters through the
    /// engine's native signal and the probe then finds the host window fullscreen.</summary>
    [Fact]
    public Task WebView2GrantedPageFullscreenNeverTakesTheFallback() => WithShell(false, (shell, page, host, _) =>
    {
        var media = ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared;
        try
        {
            media.ReplaceSession(ConditioningControlPanel.Services.Browser.BrowserMediaSession.MediaOwner.Autonomy, takeover: true);
            media.OnMediaPlaying(60);
            var scripts = new List<string>();
            host.FullscreenGestureInvoker = _ => { host.OnNativeFullscreenEntered(); return Task.CompletedTask; };
            host.ScriptInvoker = script =>
            {
                lock (scripts) scripts.Add(script);
                return Task.FromResult<string?>(script == ConditioningControlPanel.Services.Browser.TakeoverFullscreenRetry.StateProbeScript
                    ? System.Text.Json.JsonSerializer.Serialize("{\"fs\":true,\"vw\":1920,\"vh\":1080,\"ww\":1920,\"wh\":1080}")
                    : script == WebHostTakeover.FullscreenFallbackScript ? "true" : null);
            };
            bool Probed() { lock (scripts) return scripts.Contains(ConditioningControlPanel.Services.Browser.TakeoverFullscreenRetry.StateProbeScript); }
            shell.TakeoverFocusForTest = _ => { };
            shell.TakeoverFocusDelay = () => Task.CompletedTask;
            shell.TakeoverReportSchedule = (run, _) => Dispatcher.UIThread.Post(run);
            shell.ArmTakeoverGestureRetry(host);
            shell.OnBrowserMediaMessage(TakeoverAsk);
            shell.OnBrowserMediaMessage(TakeoverDenied);
            DrainFs();
            Assert.NotNull(shell.BrowserTakeoverWindow);                   // entered through the page's fullscreen
            shell.OnBrowserMediaMessage(RecheckDenied);                      // a late re-check refusal changes nothing
            PumpUntil(Probed);
            lock (scripts) Assert.DoesNotContain(WebHostTakeover.FullscreenFallbackScript, scripts);
        }
        finally { media.OnMediaStopped("test"); }
    });

    [Fact]
    public Task NativeFullscreenExitLeavesTakeoverToThePage() => WithShell(false, (shell, _, host, _) =>
    {
        var media = ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared;
        try
        {
            media.ReplaceSession(ConditioningControlPanel.Services.Browser.BrowserMediaSession.MediaOwner.Autonomy, takeover: true);
            host.OnNativeFullscreenEntered();
            DrainFs();
            Assert.NotNull(shell.BrowserTakeoverWindow);
            host.OnWebMessage("ccp_browser_fullscreen_off");
            DrainFs();
            Assert.Null(shell.BrowserTakeoverWindow);
            Assert.True(media.IsTakeover); // the page's own fsExit reports a real fullscreen exit
        }
        finally { media.OnMediaStopped("test"); }
    });

    // WPF BrowserFullscreenGate.cs:43-131, MainWindow.Browser.cs:1196-1200, 2889-2895 (#1649): page exits right after an
    // app-started takeover's enter are the reparent, not the user, so the host stays and the takeover is kept.
    [Fact]
    public Task TakeoverPageExitsDuringTheEnterAreHeldButEscapeIsNot() => WithShell(false, (shell, page, host, _) =>
    {
        var media = ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared;
        try
        {
            media.ReplaceSession(ConditioningControlPanel.Services.Browser.BrowserMediaSession.MediaOwner.Autonomy, takeover: true);
            shell.ArmTakeoverGestureRetry(host);
            host.OnNativeFullscreenEntered();
            DrainFs();
            var window = shell.BrowserTakeoverWindow!;
            host.OnNativeFullscreenExited();
            host.OnWebMessage("ccp_browser_fullscreen_off");
            shell.OnBrowserMediaMessage("{\"type\":\"fsExit\"}");
            DrainFs();
            Assert.Same(window, shell.BrowserTakeoverWindow);
            Assert.True(media.IsTakeover);
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            AssertBackInCard(shell, page, host, window);
        }
        finally { media.OnMediaStopped("test"); }
    });

    // Safety: panic ends the hold, so a late page fullscreen after it leaves the moment the page exits.
    [Fact]
    public Task PanicEndsTheTakeoverExitHold() => WithShell(false, (shell, page, host, _) =>
    {
        shell.ArmTakeoverGestureRetry(host);
        host.OnNativeFullscreenEntered();
        DrainFs();
        PanicSurfaces.StopAll("takeover exit hold test", shell);
        Assert.Null(shell.BrowserTakeoverWindow);
        host.OnNativeFullscreenEntered();
        DrainFs();
        var late = shell.BrowserTakeoverWindow!;
        host.OnNativeFullscreenExited();
        DrainFs();
        AssertBackInCard(shell, page, host, late);
    });

    [Fact]
    public Task WebKitStopDuringPageSetupRestoresPageAndNeverEnters() => WithShell(false, (shell, page, host, _) =>
    {
        var scripts = new List<string>();
        var setup = new TaskCompletionSource<string?>();
        host.TakeoverFullscreenFallbackOverride = true;
        host.ScriptInvoker = script => { scripts.Add(script); return script == WebHostTakeover.FullscreenFallbackScript ? setup.Task : Task.FromResult<string?>(null); };
        shell.TakeoverFocusForTest = _ => { };
        shell.TakeoverFocusDelay = () => Task.CompletedTask;
        shell.ArmTakeoverGestureRetry(host);
        shell.OnBrowserMediaMessage("{\"type\":\"fsAsk\"}");
        shell.OnBrowserMediaMessage("{\"type\":\"fsDenied\",\"activation\":false}");
        shell.OnBrowserMediaMessage("{\"type\":\"fsDenied\",\"activation\":false}");
        Assert.Single(scripts, s => s == WebHostTakeover.FullscreenFallbackScript);
        shell.EndWebVideoTakeover();
        setup.SetResult("true");
        Dispatcher.UIThread.RunJobs();
        Assert.Null(shell.BrowserTakeoverWindow);
        Assert.Contains(host, page.BrowserContainer.Children);
        Assert.Contains(WebHostTakeover.FullscreenFallbackCleanupScript, scripts);
    });

    [Fact]
    public Task WebKitNavigationDuringFocusDelayCancelsRetry() => WithShell(false, (shell, _, host, _) =>
    {
        var scripts = new List<string>();
        var delay = new TaskCompletionSource();
        host.TakeoverFullscreenFallbackOverride = true;
        host.ScriptInvoker = script => { scripts.Add(script); return Task.FromResult<string?>("true"); };
        shell.TakeoverFocusForTest = _ => { };
        shell.TakeoverFocusDelay = () => delay.Task;
        shell.ArmTakeoverGestureRetry(host);
        shell.OnBrowserMediaMessage("{\"type\":\"fsAsk\"}");
        shell.OnBrowserMediaMessage("{\"type\":\"fsDenied\",\"activation\":false}");
        host.NewScrolllerEngine()(true);
        var navigation = new WebViewNavigationStartingEventArgs { Request = new Uri("https://127.0.0.1/next") };
        host.OnNavigationStarted(null, navigation);
        Assert.False(navigation.Cancel);
        delay.SetResult();
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(WebHostTakeover.FullscreenFallbackScript, scripts);
        Assert.Null(shell.BrowserTakeoverWindow);
    });

    [Theory]
    [InlineData(1920, false, -1, "hand", 100)]
    [InlineData(1920, true, -1, "hand", 2020)]
    [InlineData(1920, true, -1, "session", 100)]
    [InlineData(1920, true, -1, "armed", 100)]
    [InlineData(0, false, 1, "hand", 2020)]
    public Task EmbeddedFullscreenTargetsContentScreenUnlessHandAlreadyOnContent(
        int panelX, bool dualMonitor, int globalTarget, string mode, int expectedX) => WithShell(dualMonitor, (shell, _, host, _) =>
    {
        var media = ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared;
        CoreSettings.Current.GlobalTargetMonitor = globalTarget;
        shell.Position = new PixelPoint(panelX + 50, 50);
        try
        {
            if (mode == "session") media.ReplaceSession(ConditioningControlPanel.Services.Browser.BrowserMediaSession.MediaOwner.Autonomy, takeover: true);
            else if (mode == "armed") shell.ArmTakeoverGestureRetry(host);
            host.OnNativeFullscreenEntered();
            DrainFs();
            Assert.Equal(expectedX, shell.BrowserTakeoverWindow!.Position.X);
        }
        finally { media.OnMediaStopped("test"); }
    });

    private static void SimulateActivated(Window window) =>
        typeof(WindowBase).GetMethod("HandleActivated", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(window, null);

    [Fact]
    public Task EmbeddedFullscreenRaisesOnlyVisibleEffectsInOrderOnEntryActivationTickAndExit() => WithShell(false, (shell, page, host, _) =>
    {
        var tint = new ConditioningControlPanel.Avalonia.Views.Overlays.TintOverlayWindow();
        var spiral = new ConditioningControlPanel.Avalonia.Views.Overlays.SpiralOverlayWindow();
        var flash = new ConditioningControlPanel.Avalonia.Views.Overlays.FlashOverlayWindow(
            new global::Avalonia.Media.Imaging.WriteableBitmap(new PixelSize(1, 1), new Vector(96, 96)));
        var sub = new ConditioningControlPanel.Avalonia.Views.Overlays.SubliminalOverlayWindow("test");
        var bubble = new ConditioningControlPanel.Avalonia.Views.Overlays.BubbleOverlayWindow(0, new PixelRect(0, 0, 100, 100), 1.0);
        var stage = new ConditioningControlPanel.Avalonia.Views.Overlays.SharedOverlayStageWindow { Topmost = true };   // pinned: an unpinned stage is never re-raised
        // A Free Desktop (unpinned) stage is never raised (WPF ChaosBubbleHostOverlay.cs:137-146 GetActiveHandle, OverlayService.cs:3374).
        var unpinned = new ConditioningControlPanel.Avalonia.Views.Overlays.SharedOverlayStageWindow { Topmost = false };
        var hiddenTint = new ConditioningControlPanel.Avalonia.Views.Overlays.TintOverlayWindow();
        var lockCard = new LockCardWindow();
        var notices = new ConditioningControlPanel.Avalonia.Views.Overlays.FriendNotices();
        var plain = new Window();
        var visible = new Window[] { plain, notices, lockCard, unpinned, stage, bubble, sub, flash, spiral, tint };
        var expected = new Window[] { tint, spiral, flash, sub, bubble, stage };
        foreach (var w in visible) w.Show();
        var raised = new List<Window>();
        shell.BrowserFullscreenEffectWindows = () => new[] { hiddenTint }.Concat(visible);
        shell.RaiseBrowserFullscreenEffect = raised.Add;
        try
        {
            host.OnNativeFullscreenEntered();
            DrainFs();
            Assert.Equal(expected, raised);
            Assert.True(shell.IsBrowserFullscreenEffectTimerRunning);
            Assert.Equal(TimeSpan.FromMilliseconds(500), shell.BrowserFullscreenEffectTimerInterval);

            raised.Clear();
            SimulateActivated(shell.BrowserTakeoverWindow!);
            Assert.Equal(expected, raised);

            raised.Clear();
            shell.TickBrowserFullscreenEffects();
            Assert.Equal(expected, raised);

            raised.Clear();
            host.OnWebMessage("ccp_browser_fullscreen_off");
            DrainFs();
            Assert.False(shell.IsBrowserFullscreenEffectTimerRunning);
            Assert.Equal(expected, raised);

            raised.Clear();
            shell.TickBrowserFullscreenEffects();
            Assert.Empty(raised);
        }
        finally
        {
            foreach (var w in visible) w.Close();
            hiddenTint.Close();
        }
    });

    [Fact]
    public Task PopoutFullscreenRaisesEffectsThroughX11RaiseOnEntryActivationTickAndStopsOnExit() => WithShell(false, (shell, page, host, _) =>
    {
        var tint = new ConditioningControlPanel.Avalonia.Views.Overlays.TintOverlayWindow();
        var spiral = new ConditioningControlPanel.Avalonia.Views.Overlays.SpiralOverlayWindow();
        var stage = new ConditioningControlPanel.Avalonia.Views.Overlays.SharedOverlayStageWindow { Topmost = true };   // pinned: an unpinned stage is never re-raised
        // A Free Desktop (unpinned) stage is never raised (WPF ChaosBubbleHostOverlay.cs:137-146 GetActiveHandle, OverlayService.cs:3374).
        var unpinned = new ConditioningControlPanel.Avalonia.Views.Overlays.SharedOverlayStageWindow { Topmost = false };
        var notices = new ConditioningControlPanel.Avalonia.Views.Overlays.FriendNotices();
        var visible = new Window[] { notices, unpinned, stage, spiral, tint };
        var expected = new TopLevel[] { tint, spiral, stage };
        foreach (var w in visible) w.Show();
        var raised = new List<TopLevel>();
        var prevRaise = X11Overlay.RaiseRequestedForTests;
        X11Overlay.RaiseRequestedForTests = raised.Add;
        shell.BrowserFullscreenEffectWindows = () => visible;
        try
        {
            page.FindControl<Button>("BtnPopOutBrowser")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var popout = shell.BrowserPopoutWindow!;

            host.OnNativeFullscreenEntered();
            DrainFs();
            Assert.Equal(expected, raised);
            Assert.True(shell.IsBrowserFullscreenEffectTimerRunning);

            raised.Clear();
            popout.Topmost = false;
            SimulateActivated(popout);
            Assert.True(popout.Topmost);
            Assert.Equal(expected, raised);

            raised.Clear();
            shell.TickBrowserFullscreenEffects();
            Assert.Equal(expected, raised);

            raised.Clear();
            host.OnNativeFullscreenExited();
            DrainFs();
            Assert.False(shell.IsBrowserFullscreenEffectTimerRunning);
            Assert.Equal(expected, raised);

            raised.Clear();
            shell.TickBrowserFullscreenEffects();
            Assert.Empty(raised);
        }
        finally
        {
            X11Overlay.RaiseRequestedForTests = prevRaise;
            foreach (var w in visible) w.Close();
        }
    });

    [Fact]
    public Task BrowserFullscreenSkipsEffectRaiseWhileMandatoryVideoIsPlaying() => WithShell(false, (shell, page, host, _) =>
    {
        var tint = new ConditioningControlPanel.Avalonia.Views.Overlays.TintOverlayWindow();
        var spiral = new ConditioningControlPanel.Avalonia.Views.Overlays.SpiralOverlayWindow();
        tint.Show();
        spiral.Show();
        var raised = new List<Window>();
        shell.BrowserFullscreenEffectWindows = () => new Window[] { spiral, tint };
        shell.RaiseBrowserFullscreenEffect = raised.Add;
        var prevVideo = CoreEngine.Video;
        try
        {
            CoreEngine.Video = new MandatoryVideoScheduler(null!);
            var playingField = typeof(MandatoryVideoScheduler).GetField("_playing", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            playingField.SetValue(CoreEngine.Video, true);

            host.OnNativeFullscreenEntered();
            DrainFs();
            SimulateActivated(shell.BrowserTakeoverWindow!);
            shell.TickBrowserFullscreenEffects();
            Assert.Empty(raised);

            playingField.SetValue(CoreEngine.Video, false);
            shell.TickBrowserFullscreenEffects();
            Assert.Equal(new Window[] { tint, spiral }, raised);
        }
        finally
        {
            CoreEngine.Video = prevVideo;
            tint.Close();
            spiral.Close();
        }
    });

    [Fact]
    public Task PanicStopsBrowserFullscreenEffectTimerAndDoesNotRaiseAfterPanic() => WithShell(false, (shell, page, host, _) =>
    {
        var tint = new ConditioningControlPanel.Avalonia.Views.Overlays.TintOverlayWindow();
        tint.Show();
        var raised = new List<Window>();
        shell.BrowserFullscreenEffectWindows = () => new Window[] { tint };
        shell.RaiseBrowserFullscreenEffect = raised.Add;
        try
        {
            host.OnNativeFullscreenEntered();
            DrainFs();
            Assert.True(shell.IsBrowserFullscreenEffectTimerRunning);
            PanicSurfaces.StopAll("browser fullscreen raise panic test", shell);
            Assert.False(shell.IsBrowserFullscreenEffectTimerRunning);
            raised.Clear();
            shell.TickBrowserFullscreenEffects();
            Assert.Empty(raised);
            Assert.False(shell.IsBrowserFullscreenEffectTimerRunning);
        }
        finally
        {
            tint.Close();
        }
    });

    [Fact]
    public Task ClosingTheTakeoverWindowStopsTheEffectTimer() => WithShell(false, (shell, page, host, _) =>
    {
        var raised = new List<Window>();
        shell.BrowserFullscreenEffectWindows = Array.Empty<Window>;
        shell.RaiseBrowserFullscreenEffect = raised.Add;
        host.OnNativeFullscreenEntered();
        DrainFs();
        Assert.True(shell.IsBrowserFullscreenEffectTimerRunning);
        shell.BrowserTakeoverWindow!.Close();
        Assert.False(shell.IsBrowserFullscreenEffectTimerRunning);
    });
}
