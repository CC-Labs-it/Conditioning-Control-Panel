// WPF MainWindow.Browser.cs:2814-2859, 2889-2936, 2953-3136.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Browser;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

public partial class MainShellWindow
{
    private Window? _browserFullscreenWindow;
    private WindowState _browserPreviousState;
    private WindowDecorations _browserPreviousDecorations;
    private bool _browserPreviousTopmost, _browserPreviousCanResize;
    private WebHost? _browserFullscreenHost;
    private long _browserFullscreenSession;
    private long? _browserNavigationFullscreenSession;
    // Embedded mode (WPF :2995-3055): the page moves into a window CCP owns and closes again on exit.
    private Window? _browserTakeoverWindow;
    internal Window? BrowserTakeoverWindow => _browserTakeoverWindow;
    private bool _browserTakeoverClosing;
    private double? _browserPreFullscreenZoom;
    private readonly BrowserFullscreenGate _browserFsGate = new();
    private readonly List<IDisposable> _takeoverReassertTimers = new();
    internal int PendingTakeoverReassertTimerCount => _takeoverReassertTimers.Count;
    // WPF OverlayService.cs:124-163, 595, 969-1010, 3250-3381; BrowserService.cs:575, 1417, 1506:
    // keep visible effect windows above a topmost fullscreen browser on entry, activation, 500 ms tick and exit.
    private DispatcherTimer? _browserFullscreenEffectTimer;
    internal Func<IEnumerable<Window>> BrowserFullscreenEffectWindows = Overlays.SharedOverlayHost.DefaultEffectWindows;
    internal Action<Window> RaiseBrowserFullscreenEffect = w => X11Overlay.Raise(w);
    internal bool IsBrowserFullscreenEffectTimerRunning => _browserFullscreenEffectTimer?.IsEnabled == true;
    internal TimeSpan? BrowserFullscreenEffectTimerInterval => _browserFullscreenEffectTimer?.Interval;
    // WPF :3090-3141 (#1639): live copies of the fullscreen host on the other content screens, never a display clone.
    // Windows: a DWM thumbnail. Linux (X11 and XWayland): the host's Composite picture scaled in by Render. Null
    // elsewhere: no platform draws a copy there, so no copy window opens at all (no shown-then-closed flash).
    internal static Func<TopLevel, TopLevel, IDisposable?>? BrowserCopyThumbnail =
        PlatformBrowserCopyThumbnail(OperatingSystem.IsWindows(), OperatingSystem.IsLinux());
    internal static Func<TopLevel, TopLevel, IDisposable?>? PlatformBrowserCopyThumbnail(bool windows, bool linux) =>
        windows ? Win32BrowserCopyThumb.Open : linux ? X11BrowserCopyThumb.Open : null;
    private readonly List<(Window Copy, IDisposable Thumb)> _browserCopies = new();
    // X11: CanResize = false pins WM_NORMAL_HINTS min = max to the window's current size, so the window manager keeps a
    // fullscreen host at its 400x300 start (_NET_WM_STATE_FULLSCREEN set, never applied: seen on openbox, desk :78).
    // The host is borderless, so it shows no grips either way; Windows keeps WPF's ResizeMode.NoResize.
    internal static bool FullscreenCanResize = PlatformFullscreenCanResize(OperatingSystem.IsLinux());
    internal static bool PlatformFullscreenCanResize(bool linux) => linux;
    private Window? _browserCopiesHost;
    internal IReadOnlyList<Window> BrowserFullscreenCopies => _browserCopies.Select(c => c.Copy).ToList();

    private void ReassertBrowserFullscreenEffects() =>
        Overlays.SharedOverlayHost.ReassertEffects(BrowserFullscreenEffectWindows, RaiseBrowserFullscreenEffect);

    internal void TickBrowserFullscreenEffects()
    {
        if (_browserFullscreenWindow == null) { StopBrowserFullscreenEffectTimer(); return; }
        ReassertBrowserFullscreenEffects();
    }

    private void StartBrowserFullscreenEffectTimer()
    {
        if (_browserFullscreenEffectTimer == null)
        {
            _browserFullscreenEffectTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _browserFullscreenEffectTimer.Tick += (_, _) => TickBrowserFullscreenEffects();
        }
        _browserFullscreenEffectTimer.Start();
    }

    private void StopBrowserFullscreenEffectTimer() => _browserFullscreenEffectTimer?.Stop();

    // A page may report exit; native signals and the guarded takeover fallback can enter.
    private const string BrowserFullscreenExitScript = @"(function(){
        if(window.__ccpBrowserFsExit)return;
        function changed(){if(document.fullscreenElement||document.webkitFullscreenElement)return;
            var w=window.chrome&&window.chrome.webview;
            if(w&&w.postMessage)w.postMessage('ccp_browser_fullscreen_off');
            else if(window.invokeCSharpAction)window.invokeCSharpAction('ccp_browser_fullscreen_off');}
        function dbl(e){e.preventDefault();e.stopImmediatePropagation();
            var w=window.chrome&&window.chrome.webview;
            if(w&&w.postMessage)w.postMessage('ccp_browser_fullscreen_off');
            else if(window.invokeCSharpAction)window.invokeCSharpAction('ccp_browser_fullscreen_off');}
        window.__ccpBrowserFsExit={changed:changed,dbl:dbl};
        document.addEventListener('fullscreenchange',changed);
        document.addEventListener('webkitfullscreenchange',changed);
        window.addEventListener('dblclick',dbl,true);
        document.addEventListener('dblclick',dbl,true);
    })();";

    private const string BrowserFullscreenCleanupScript = "try { if (window.__ccpTakeoverFallbackExit) window.__ccpTakeoverFallbackExit(); var f=window.__ccpBrowserFsExit; if(f){ document.removeEventListener('fullscreenchange',f.changed); document.removeEventListener('webkitfullscreenchange',f.changed); window.removeEventListener('dblclick',f.dbl,true); document.removeEventListener('dblclick',f.dbl,true); delete window.__ccpBrowserFsExit; } if (document.fullscreenElement) document.exitFullscreen(); else if (document.webkitFullscreenElement) document.webkitExitFullscreen(); } catch (_) {}";

    // An engine may complete a queued install after panic, native exit, or navigation.
    private async Task InstallBrowserFullscreenExitScriptAsync(WebHost host)
    {
        await host.InvokeScriptAsync(BrowserFullscreenExitScript);
        if (_browserFullscreenWindow == null) await host.InvokeScriptAsync(BrowserFullscreenCleanupScript);
    }

    private void InitializeBrowserFullscreen()
    {
        _browserFullscreenHost = BrowserView;
        if (_browserFullscreenHost == null) return;
        _browserFullscreenHost.NativeFullscreenEntered += BrowserFullscreenPageEntered;
        _browserFullscreenHost.NativeFullscreenExited += BrowserFullscreenPageExited;
        _browserFullscreenHost.NavigationBeginning += BrowserFullscreenNavigationStarted;
        _browserFullscreenHost.NavigationCompleted += BrowserFullscreenNavigation;
        _browserFullscreenHost.WebMessage += BrowserFullscreenMessage;
    }

    private void BrowserFullscreenNavigationStarted()
    {
        CancelTakeoverGestureRetry();
        _browserNavigationFullscreenSession = _browserFullscreenWindow == null ? null : _browserFullscreenSession;
        ExitBrowserPopoutFullscreen();
    }

    private void BrowserFullscreenNavigation(Uri url)
    {
        var session = _browserNavigationFullscreenSession;
        _browserNavigationFullscreenSession = null;
        // A later fullscreen entry belongs to the loading page, not the navigation being completed.
        if (session != null && session == _browserFullscreenSession) ExitBrowserPopoutFullscreen();
    }

    private void BrowserFullscreenMessage(string message)
    {
        if (message.Trim().Trim('"') != "ccp_browser_fullscreen_off" || HoldsTakeoverPageExit()) return;
        if (_browserFullscreenWindow != null && _takeoverFallbackSession == _browserFullscreenSession)
        {
            ExitBrowserFullscreenByUser();
            return;
        }
        QueueBrowserFullscreenRequest(false);
    }

    private void BrowserFullscreenPageEntered()
    {
        _browserFsGate.NoteEnterWish(Environment.TickCount64);
        QueueBrowserFullscreenRequest(true);
    }

    private void BrowserFullscreenPageExited()
    {
        if (!HoldsTakeoverPageExit()) QueueBrowserFullscreenRequest(false);
    }

    // WPF MainWindow.Browser.cs:3026-3069: callbacks only record the latest wish and post one drain
    // at Normal priority, so concurrent or back-to-back flips never race or run nested inside a native callback.
    private void QueueBrowserFullscreenRequest(bool fullscreen)
    {
        if (_browserFullscreenHost == null) return;
        if (!_browserFsGate.Request(fullscreen)) return;
        Dispatcher.UIThread.Post(DrainBrowserFullscreenRequest, DispatcherPriority.Normal);
    }

    private void DrainBrowserFullscreenRequest()
    {
        var wish = _browserFsGate.Take();
        if (!BrowserFullscreenGate.ShouldApply(wish, _browserFullscreenWindow != null)) return;
        try { HandleBrowserFullscreenChanged(wish!.Value); }
        catch (Exception ex) { Serilog.Log.Error(ex, "Browser fullscreen change failed"); }
    }

    private void HandleBrowserFullscreenChanged(bool isFullscreen)
    {
        if (_browserFullscreenHost == null) return;
        if (isFullscreen) EnterBrowserFullscreen();
        else ExitBrowserPopoutFullscreen();
    }

    // WPF MainWindow.Browser.cs:2889-2895 (#1649): the reparent dropped the takeover page's fullscreen for a
    // moment; keep the host, the re-check asks the page back in. The gesture fallback never enters page
    // fullscreen, so its exits are always the user's.
    private bool HoldsTakeoverPageExit()
    {
        if ((_browserFullscreenWindow != null && _takeoverFallbackSession == _browserFullscreenSession) ||
            !_browserFsGate.HoldsExit(Environment.TickCount64)) return false;
        Serilog.Log.Information("Web takeover fullscreen: page exit held during the enter");
        return true;
    }

    private void CancelTakeoverReassertTimers()
    {
        foreach (var timer in _takeoverReassertTimers) timer.Dispose();
        _takeoverReassertTimers.Clear();
    }

    // WPF MainWindow.Browser.cs:2906-2923: ask the takeover page back into fullscreen after 700 ms and once the
    // hold is over, unless a newer enter or exit started.
    private void ReassertTakeoverFullscreenLater(WebHost host, int transition)
    {
        CancelTakeoverReassertTimers();
        foreach (var delayMs in new[] { 700L, BrowserFullscreenGate.TakeoverHoldMs + 200 })
        {
            IDisposable? handle = null;
            handle = global::Avalonia.Threading.DispatcherTimer.RunOnce(() =>
            {
                if (handle != null) _takeoverReassertTimers.Remove(handle);
                if (!_browserFsGate.IsCurrent(transition) || _browserFullscreenWindow == null) return;
                _ = host.InvokeScriptAsync(WebHostTakeover.FullscreenRecheckScript);
            }, TimeSpan.FromMilliseconds(delayMs));
            _takeoverReassertTimers.Add(handle);
        }
    }

    private void EnterBrowserFullscreen()
    {
        if (_browserFullscreenWindow != null || _browserFullscreenHost is not { } host) return;
        // WPF MainWindow.Browser.cs:3038-3047 RemoteBrowserStopRule.RefuseFullscreen: a late fullscreen
        // event from a stopped page must not reopen a topmost host under the remote card, while an
        // app-started takeover passes while armed (a stop or panic clears the arm).
        var now = Environment.TickCount64;
        var takeoverArmed = _browserFsGate.TakeoverArmed(now);
        if (RemoteBrowserStopRule.RefuseFullscreen(
            Named<Border>("RemoteControlOverlay")?.IsVisible == true, _remoteBrowserVideoActive, takeoverArmed))
        {
            Serilog.Log.Information("Browser fullscreen refused under the remote card (no takeover armed)");
            _ = host.InvokeScriptAsync(BrowserFullscreenCleanupScript);
            return;
        }
        var takeover = takeoverArmed || ReferenceEquals(_takeoverRetryHost, host) || BrowserMediaSession.Shared.IsTakeover;
        CancelTakeoverGestureRetry();
        var window = _browserPopoutWindow;
        var page = BrowserPage;
        if (window == null && (page == null || !page.BrowserContainer.Children.Contains(host)))
        {
            // Preview bug 8: this return was silent, so a log could not tell it from "the page never asked".
            Serilog.Log.Information("Browser fullscreen skipped: the browser is not in its card (takeover = {Takeover})", takeover);
            return;
        }
        var (allScreens, contentScreens) = GlobalContentScreens();
        if (window == null)
        {
            var screen = PickFullscreenScreen(takeover, allScreens, contentScreens)?.Bounds ?? default;
            // WPF :3011-3024: borderless, topmost, off the taskbar, shown small and then sized to the screen.
            window = new Window
            {
                WindowDecorations = WindowDecorations.None, CanResize = FullscreenCanResize, ShowInTaskbar = false, Topmost = true,
                Background = Brushes.Black, WindowStartupLocation = WindowStartupLocation.Manual,
                Position = new global::Avalonia.PixelPoint(screen.X + 100, screen.Y + 100), Width = 400, Height = 300,
            };
            _browserTakeoverWindow = window;
            window.Closing += BrowserTakeoverClosing;
        }
        _browserFullscreenWindow = window;
        _browserFullscreenSession++;
        var transition = _browserFsGate.BeginTransition();
        var takeoverEnter = _browserFsGate.NoteEnterApplied(now); // WPF :3181-3183
        _ = InstallBrowserFullscreenExitScriptAsync(host);
        _browserPreviousState = window.WindowState;
        _browserPreviousDecorations = window.WindowDecorations;
        _browserPreviousTopmost = window.Topmost;
        _browserPreviousCanResize = window.CanResize;
        window.Activated += BrowserFullscreenActivated;
        window.Deactivated += BrowserFullscreenDeactivated;
        window.AddHandler(KeyDownEvent, BrowserFullscreenKeyDown, RoutingStrategies.Tunnel);
        try
        {
            // WPF :2963-2964: the page runs at 100 % while it fills the screen.
            _browserPreFullscreenZoom = host.BrowserZoom;
            if (_browserPreFullscreenZoom != null) host.SetBrowserZoom(1.0);
            if (window == _browserTakeoverWindow && page != null)
            {
                using (host.BeginReparenting())
                {
                    page.BrowserContainer.Children.Remove(host);
                    window.Content = host;
                    window.Show();
                }
                page.SyncBrowserPrompt();
            }
            else
            {
                window.WindowDecorations = WindowDecorations.None;
                window.CanResize = FullscreenCanResize;
                window.Topmost = true;
            }
            window.WindowState = WindowState.FullScreen;
            if (takeoverEnter) ReassertTakeoverFullscreenLater(host, transition);
            StartBrowserFullscreenEffectTimer();
            ReassertBrowserFullscreenEffects();
            ShowBrowserFullscreenCopiesLater(window, _browserFullscreenSession);
            Serilog.Log.Information("Browser entered fullscreen (takeover = {Takeover})", takeover); // WPF MainWindow.Browser.cs:3375
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Browser fullscreen entry failed");
            ExitBrowserPopoutFullscreen();
        }
    }

    // The screens a browser fullscreen may use: "Show content on" (WPF App.GetGlobalScreens :2833), narrowed to the
    // video monitor when that is one of them. With videos on one monitor and content on all, a browser video still
    // spread over every screen (ccp-bugs #2037). Never a screen without content: the effects would play elsewhere (#1720).
    private (IReadOnlyList<Screen> All, Screen[] Content) GlobalContentScreens()
    {
        var screens = ScreenList.Enumerate(this);
        var s = CoreSettings.Current;
        var shown = Overlays.PinkFilterOverlay.ResolveScreenIndices(Services.UI.MonitorTarget.FollowGlobal, s.GlobalTargetMonitor,
            s.DualMonitorEnabled, screens.Count, screens.ToList().FindIndex(x => x.IsPrimary));
        if (shown.Contains(s.VideoTargetMonitor)) shown = new[] { s.VideoTargetMonitor };
        return (screens, shown.Select(i => screens[i]).ToArray());
    }

    // WPF ShowBrowserFullscreenMirrorsLater (:3099-3133): queued after the switch; a newer enter or exit stands it down.
    private void ShowBrowserFullscreenCopiesLater(Window host, long session) => Dispatcher.UIThread.Post(() =>
    {
        if (_browserFullscreenWindow != host || _browserFullscreenSession != session) return;
        CloseBrowserFullscreenCopies();
        if (BrowserCopyThumbnail is not { } thumbnail) return;
        try
        {
            var (all, content) = GlobalContentScreens();
            var hostScreen = (ScreenList.QueryOverride != null ? all.FirstOrDefault(s => s.Bounds.Contains(host.Position)) : null)
                ?? Screens.ScreenFromWindow(host);
            var extra = BrowserFullscreenMirrorRule.ExtraScreens(ScreenKey(hostScreen), content.Select(ScreenKey));
            if (extra.Count == 0) return;
            _browserCopiesHost = host;
            host.SizeChanged += BrowserCopiesRepoint;
            foreach (var screen in content.Where(s => extra.Contains(ScreenKey(s)!))) OpenBrowserFullscreenCopy(host, screen, thumbnail);
            Serilog.Log.Information("Browser fullscreen copied to {Count} of {Asked} more screen(s)", _browserCopies.Count, extra.Count);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning("Browser fullscreen copies failed: {Error}", ex.Message);
            CloseBrowserFullscreenCopies();
        }
    }, DispatcherPriority.Background);

    // WPF Mirror (:144-245, 5e7bb01c54): black, borderless, never activated, owned by the host so it stays above it,
    // follows its topmost and closes with it. A click hands focus to the host; a double-click leaves fullscreen.
    private void OpenBrowserFullscreenCopy(Window host, Screen screen, Func<TopLevel, TopLevel, IDisposable?> thumbnail)
    {
        var scale = screen.Scaling > 0 ? screen.Scaling : 1.0;
        var copy = new Window
        {
            WindowDecorations = WindowDecorations.None, CanResize = false, ShowInTaskbar = false, ShowActivated = false,
            Topmost = host.Topmost, Background = Brushes.Black, WindowStartupLocation = WindowStartupLocation.Manual,
            Position = screen.Bounds.Position, Width = screen.Bounds.Width / scale, Height = screen.Bounds.Height / scale,
            Title = "Fullscreen copy",
        };
        copy.Show(host);
        IDisposable? thumb = null;
        try { thumb = thumbnail(host, copy); }
        catch (Exception ex) { Serilog.Log.Debug("Browser fullscreen copy thumbnail: {E}", ex.Message); }
        if (thumb == null) { copy.Close(); return; }
        copy.PointerPressed += (_, _) => { if (_browserFullscreenWindow == host) host.Activate(); };
        copy.DoubleTapped += (_, _) => Dispatcher.UIThread.Post(() => { if (_browserFullscreenWindow == host) ExitBrowserPopoutFullscreen(); });
        copy.SizeChanged += BrowserCopiesRepoint;
        _browserCopies.Add((copy, thumb));
    }

    private void BrowserCopiesRepoint(object? sender, SizeChangedEventArgs e)
    {
        foreach (var (_, thumb) in _browserCopies)
        {
            (thumb as Win32BrowserCopyThumb)?.Point();
            (thumb as X11BrowserCopyThumb)?.Point();
        }
    }

    private void CloseBrowserFullscreenCopies()
    {
        if (_browserCopiesHost is { } host) host.SizeChanged -= BrowserCopiesRepoint;
        _browserCopiesHost = null;
        var copies = _browserCopies.ToArray();
        _browserCopies.Clear();
        foreach (var (copy, thumb) in copies)
        {
            try { thumb.Dispose(); copy.SizeChanged -= BrowserCopiesRepoint; copy.Close(); }
            catch (Exception ex) { Serilog.Log.Debug("Browser fullscreen copy close: {E}", ex.Message); }
        }
    }

    // WPF MainWindow.Browser.cs:3199-3211: takeovers use the primary content screen; hand fullscreens stay
    // on the panel's screen when it already shows content, otherwise move to the primary content screen.
    private Screen? PickFullscreenScreen(bool takeover, IReadOnlyList<Screen> allScreens, Screen[] contentScreens)
    {
        var panelScreen = (ScreenList.QueryOverride != null ? allScreens.FirstOrDefault(s => s.Bounds.Contains(Position)) : null)
            ?? Screens.ScreenFromWindow(this);
        if (!takeover && BrowserFullscreenScreen.PanelShowsContent(ScreenKey(panelScreen), contentScreens.Select(ScreenKey)))
            return panelScreen;
        return contentScreens.FirstOrDefault(s => s.IsPrimary) ?? contentScreens.FirstOrDefault() ?? panelScreen;
    }

    // Include Bounds so identical DisplayNames (Windows friendly names) or empty names (headless/X11) stay distinct.
    private static string? ScreenKey(Screen? screen) =>
        screen == null ? null : $"{screen.DisplayName}@{screen.Bounds}";

    // Alt+F4 or the OS closing the takeover window is an exit too (WPF :3029-3048).
    private void BrowserTakeoverClosing(object? sender, WindowClosingEventArgs e)
    {
        if (sender != _browserTakeoverWindow) return;
        _browserTakeoverClosing = true;
        try { ExitBrowserFullscreenByUser(); }
        finally { _browserTakeoverClosing = false; }
    }

    private void BrowserFullscreenActivated(object? sender, EventArgs e)
    {
        if (sender != _browserFullscreenWindow) return;
        _browserFullscreenWindow.Topmost = true;
        ReassertBrowserFullscreenEffects();
    }
    private void BrowserFullscreenDeactivated(object? sender, EventArgs e)
    {
        if (sender == _browserFullscreenWindow) _browserFullscreenWindow.Topmost = false;
    }
    private void BrowserFullscreenKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape && e.Key != Key.F11) return;
        e.Handled = true;
        ExitBrowserFullscreenByUser();
    }

    internal void ExitBrowserPopoutFullscreen()
    {
        // WPF :3320-3322: any exit (panic, teardown, Esc) drops queued enters, ends the takeover hold and
        // disposes pending re-checks.
        CancelTakeoverGestureRetry();
        _browserFsGate.Clear();
        _browserFsGate.BeginTransition();
        CancelTakeoverReassertTimers();
        StopBrowserFullscreenEffectTimer();
        // WPF :3389-3390: the copies go first, before the host they show, even when the host already left.
        CloseBrowserFullscreenCopies();
        var window = _browserFullscreenWindow;
        if (window == null) return;
        _browserFullscreenWindow = null;
        window.Activated -= BrowserFullscreenActivated;
        window.Deactivated -= BrowserFullscreenDeactivated;
        window.RemoveHandler(KeyDownEvent, BrowserFullscreenKeyDown);
        var host = _browserFullscreenHost;
        _ = host?.InvokeScriptAsync(BrowserFullscreenCleanupScript);
        if (_browserPreFullscreenZoom is { } zoom) host?.SetBrowserZoom(zoom);
        _browserPreFullscreenZoom = null;
        if (window == _browserTakeoverWindow)
        {
            _browserTakeoverWindow = null;
            window.Closing -= BrowserTakeoverClosing;
            window.Topmost = false;
            if (BrowserPage is { } page && host != null)
            {
                using (host.BeginReparenting())
                {
                    window.Content = null;
                    if (!page.BrowserContainer.Children.Contains(host)) page.BrowserContainer.Children.Add(host);
                }
                page.SyncBrowserPrompt();
            }
            if (!_browserTakeoverClosing) window.Close();
        }
        else
        {
            window.WindowState = _browserPreviousState;
            window.WindowDecorations = _browserPreviousDecorations;
            window.CanResize = _browserPreviousCanResize;
            window.Topmost = _browserPreviousTopmost;
        }
        ReassertBrowserFullscreenEffects();
    }

    private void DisposeBrowserFullscreen()
    {
        CancelTakeoverGestureRetry();
        ExitBrowserPopoutFullscreen();
        _browserFullscreenEffectTimer = null;
        if (_browserFullscreenHost is not { } host) return;
        host.NativeFullscreenEntered -= BrowserFullscreenPageEntered;
        host.NativeFullscreenExited -= BrowserFullscreenPageExited;
        host.NavigationBeginning -= BrowserFullscreenNavigationStarted;
        host.NavigationCompleted -= BrowserFullscreenNavigation;
        host.WebMessage -= BrowserFullscreenMessage;
        _browserFullscreenHost = null;
    }
}
