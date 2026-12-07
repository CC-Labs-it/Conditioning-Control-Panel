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
    // WPF OverlayService.cs:124-163, 595, 969-1010, 3250-3381; BrowserService.cs:575, 1417, 1506:
    // keep visible effect windows above a topmost fullscreen browser on entry, activation, 500 ms tick and exit.
    private DispatcherTimer? _browserFullscreenEffectTimer;
    internal Func<IEnumerable<Window>> BrowserFullscreenEffectWindows = Overlays.SharedOverlayHost.DefaultEffectWindows;
    internal Action<Window> RaiseBrowserFullscreenEffect = w => X11Overlay.Raise(w);
    internal bool IsBrowserFullscreenEffectTimerRunning => _browserFullscreenEffectTimer?.IsEnabled == true;
    internal TimeSpan? BrowserFullscreenEffectTimerInterval => _browserFullscreenEffectTimer?.Interval;
    // WPF :3090-3141 (#1639): live copies of the fullscreen host on the other content screens, never a display clone.
    // Null off Windows: no platform draws a copy there, so no copy window opens at all (no shown-then-closed flash).
    internal static Func<TopLevel, TopLevel, IDisposable?>? BrowserCopyThumbnail =
        OperatingSystem.IsWindows() ? Win32BrowserCopyThumb.Open : null;
    private readonly List<(Window Copy, IDisposable Thumb)> _browserCopies = new();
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
        _browserFullscreenHost.NativeFullscreenEntered += EnterBrowserFullscreen;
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
        if (message.Trim().Trim('"') == "ccp_browser_fullscreen_off" && !HoldsTakeoverPageExit()) ExitBrowserFullscreenByUser();
    }

    private void BrowserFullscreenPageExited()
    {
        if (!HoldsTakeoverPageExit()) ExitBrowserPopoutFullscreen();
    }

    // WPF MainWindow.Browser.cs:2889-2895 (#1649): the reparent dropped the takeover page's fullscreen for a
    // moment; keep the host, the re-check asks the page back in. The gesture fallback never enters page
    // fullscreen, so its exits are always the user's.
    private bool HoldsTakeoverPageExit()
    {
        if (_browserFullscreenWindow == null || _takeoverFallbackSession == _browserFullscreenSession ||
            !_browserFsGate.HoldsExit(Environment.TickCount64)) return false;
        Serilog.Log.Information("Web takeover fullscreen: page exit held during the enter");
        return true;
    }

    // WPF MainWindow.Browser.cs:2906-2923: ask the takeover page back into fullscreen after 700 ms and once the
    // hold is over, unless a newer enter or exit started.
    private void ReassertTakeoverFullscreenLater(WebHost host, int transition)
    {
        foreach (var delayMs in new[] { 700L, BrowserFullscreenGate.TakeoverHoldMs + 200 })
            global::Avalonia.Threading.DispatcherTimer.RunOnce(() =>
            {
                if (!_browserFsGate.IsCurrent(transition) || _browserFullscreenWindow == null) return;
                _ = host.InvokeScriptAsync(WebHostTakeover.FullscreenRecheckScript);
            }, TimeSpan.FromMilliseconds(delayMs));
    }

    private void EnterBrowserFullscreen()
    {
        if (_browserFullscreenWindow != null || _browserFullscreenHost is not { } host) return;
        var takeover = ReferenceEquals(_takeoverRetryHost, host) || BrowserMediaSession.Shared.IsTakeover;
        CancelTakeoverGestureRetry();
        // WPF :2821-2828 RemoteBrowserStopRule.HideBrowser: the remote card refuses page fullscreen unless the
        // page is the controller's own video (#4423).
        if (Named<Border>("RemoteControlOverlay")?.IsVisible == true && !_remoteBrowserVideoActive)
        {
            _ = host.InvokeScriptAsync(BrowserFullscreenCleanupScript);
            return;
        }
        var window = _browserPopoutWindow;
        var page = BrowserPage;
        if (window == null && (page == null || !page.BrowserContainer.Children.Contains(host))) return;
        var (allScreens, contentScreens) = GlobalContentScreens();
        if (window == null)
        {
            var screen = PickFullscreenScreen(takeover, allScreens, contentScreens)?.Bounds ?? default;
            // WPF :3011-3024: borderless, topmost, off the taskbar, shown small and then sized to the screen.
            window = new Window
            {
                WindowDecorations = WindowDecorations.None, CanResize = false, ShowInTaskbar = false, Topmost = true,
                Background = Brushes.Black, WindowStartupLocation = WindowStartupLocation.Manual,
                Position = new global::Avalonia.PixelPoint(screen.X + 100, screen.Y + 100), Width = 400, Height = 300,
            };
            _browserTakeoverWindow = window;
            window.Closing += BrowserTakeoverClosing;
        }
        _browserFullscreenWindow = window;
        _browserFullscreenSession++;
        var transition = _browserFsGate.BeginTransition();
        var takeoverEnter = _browserFsGate.NoteEnterApplied(Environment.TickCount64); // WPF :3181-3183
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
                window.CanResize = false;
                window.Topmost = true;
            }
            window.WindowState = WindowState.FullScreen;
            if (takeoverEnter) ReassertTakeoverFullscreenLater(host, transition);
            StartBrowserFullscreenEffectTimer();
            ReassertBrowserFullscreenEffects();
            ShowBrowserFullscreenCopiesLater(window, _browserFullscreenSession);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Browser fullscreen entry failed");
            ExitBrowserPopoutFullscreen();
        }
    }

    // WPF App.GetGlobalScreens (:2833): the screens the "Show content on" pick covers.
    private (IReadOnlyList<Screen> All, Screen[] Content) GlobalContentScreens()
    {
        var screens = ScreenList.Enumerate(this);
        var s = CoreSettings.Current;
        var content = Overlays.PinkFilterOverlay.ResolveScreenIndices(Services.UI.MonitorTarget.FollowGlobal, s.GlobalTargetMonitor,
            s.DualMonitorEnabled, screens.Count, screens.ToList().FindIndex(x => x.IsPrimary)).Select(i => screens[i]).ToArray();
        return (screens, content);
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
        foreach (var (_, thumb) in _browserCopies) (thumb as Win32BrowserCopyThumb)?.Point();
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
        // WPF :3320-3322: any exit (panic, teardown, Esc) ends the takeover hold and stands down its re-checks.
        _browserFsGate.Clear();
        _browserFsGate.BeginTransition();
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
        host.NativeFullscreenEntered -= EnterBrowserFullscreen;
        host.NativeFullscreenExited -= BrowserFullscreenPageExited;
        host.NavigationBeginning -= BrowserFullscreenNavigationStarted;
        host.NavigationCompleted -= BrowserFullscreenNavigation;
        host.WebMessage -= BrowserFullscreenMessage;
        _browserFullscreenHost = null;
    }
}
