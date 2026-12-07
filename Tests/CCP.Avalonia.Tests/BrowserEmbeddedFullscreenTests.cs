using System;
using System.Collections.Generic;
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
        AssertBackInCard(shell, page, host, window);
        Assert.Equal(0.5, host.BrowserZoom);
    });

    [Fact]
    public Task EscapeAndClosingTheWindowBothReturnThePage() => WithShell(false, (shell, page, host, _) =>
    {
        host.OnNativeFullscreenEntered();
        var window = shell.BrowserTakeoverWindow!;
        window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        AssertBackInCard(shell, page, host, window);

        host.OnNativeFullscreenEntered();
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
        var window = shell.BrowserTakeoverWindow!;
        Assert.Empty(shell.BrowserFullscreenCopies);   // queued after the switch, never inside it (WPF :3101)
        var copy = SingleCopyOnTheSecondScreen(shell, window);
        host.OnNativeFullscreenExited();
        AssertCopiesClosed(shell, copy);
        Assert.Empty(topo.Calls);
        AssertBackInCard(shell, page, host, window);
    });

    [Fact]
    public Task ACopyIsSkippedWhenItsThumbnailIsRefusedAndAnExitBeforeTheQueueStandsItDown() => WithShell(true, (shell, page, host, _) =>
    {
        MainShellWindow.BrowserCopyThumbnail = (_, _) => null;
        host.OnNativeFullscreenEntered();
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(shell.BrowserFullscreenCopies);   // a black screen is worse than no copy (WPF :93)
        host.OnNativeFullscreenExited();

        int asked = 0;
        MainShellWindow.BrowserCopyThumbnail = (_, _) => { asked++; return new FakeThumb(); };
        host.OnNativeFullscreenEntered();
        host.OnNativeFullscreenExited();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, asked);
        Assert.Empty(shell.BrowserFullscreenCopies);
    });

    [Fact]
    public Task DoubleClickingACopyLeavesFullscreen() => WithShell(true, (shell, page, host, _) =>
    {
        host.OnNativeFullscreenEntered();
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
        Assert.Null(shell.BrowserTakeoverWindow);
        Assert.Equal(WindowState.FullScreen, popout.WindowState);
        Assert.Equal(1.0, host.BrowserZoom);
        var copy = SingleCopyOnTheSecondScreen(shell, popout);
        host.OnNativeFullscreenExited();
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
    public Task EngineStopEndsEmbeddedFullscreen() => WithShell(false, (shell, page, host, _) =>
    {
        host.OnNativeFullscreenEntered();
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
            Assert.Null(shell.BrowserTakeoverWindow);
            Assert.Contains(host, page.BrowserContainer.Children);

            Assert.Null(shell.PlayHypnotubeFromRemote("https://127.0.0.1/video/example-123.html"));
            host.OnNativeFullscreenEntered();
            var window = shell.BrowserTakeoverWindow!;
            Assert.Same(host, window.Content);
            Assert.Equal(WindowState.FullScreen, window.WindowState);

            // The controller's stop ends it within the same call.
            shell.StopBrowserVideoFromRemote();
            AssertBackInCard(shell, page, host, window);
        }
        finally { overlay.IsVisible = false; }
    });
}
