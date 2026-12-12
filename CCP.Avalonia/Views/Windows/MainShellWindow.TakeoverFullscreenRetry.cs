using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Services.Browser;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

public partial class MainShellWindow
{
    private WebHost? _takeoverRetryHost;
    private int _takeoverRetryGeneration;
    private bool _takeoverAsked, _takeoverRetried, _takeoverFallbackTried;
    private long _takeoverAskUntil, _takeoverFallbackSession;
    internal Func<Task> TakeoverFocusDelay = () => Task.Delay(TakeoverFullscreenRetry.FocusSettleMs);
    internal Action<WebHost>? TakeoverFocusForTest;

    internal void ArmTakeoverGestureRetry(WebHost host)
    {
        CancelTakeoverGestureRetry();
        _takeoverRetryHost = host;
        _browserFsGate.ArmTakeover(Environment.TickCount64); // WPF MainWindow.Browser.cs:967
    }

    internal void CancelTakeoverGestureRetry()
    {
        ++_takeoverRetryGeneration;
        _takeoverRetryHost = null;
        _takeoverAsked = _takeoverRetried = _takeoverFallbackTried = false;
    }

    private void NoteTakeoverFullscreenAsk()
    {
        if (_takeoverRetryHost == null) return;
        ++_takeoverRetryGeneration;
        _takeoverAsked = true;
        _takeoverRetried = false;
        _takeoverAskUntil = Environment.TickCount64 + 5000; // WPF BrowserFullscreenGate.TakeoverAskMs
    }

    // Preview bug 8: every step of the refusal path logs at Information (WPF MainWindow.Browser.cs:1179,2959 logs
    // the ask and the retry), so the next report shows which branch ran. No line carries an address.
    private void HandleTakeoverFullscreenDenied(string message)
    {
        var host = _takeoverRetryHost;
        var step = TakeoverFullscreenRetry.Decide(message, _takeoverAsked, Environment.TickCount64 > _takeoverAskUntil,
            host != null, _takeoverRetried);
        Log.Information("Web takeover fullscreen refusal: {Step}", step);
        if (step == TakeoverFullscreenRetry.DenyStep.GestureRetry && host != null)
        {
            _takeoverRetried = true;
            _ = RetryTakeoverFullscreenAsync(host, _takeoverRetryGeneration);
        }
        // Option A (preview bug 8): the gesture re-check was refused, so the host takes the screen itself.
        if (step == TakeoverFullscreenRetry.DenyStep.RecheckRefused && host != null)
            TryTakeoverHostFallback(host, _takeoverRetryGeneration, "re-check refused", pageFullscreen: false, takeoverStopped: false);
        // A re-check refusal already has its report from the first refusal.
        if (step != TakeoverFullscreenRetry.DenyStep.RecheckRefused) ReportTakeoverFullscreenLater(host ?? _browserFullscreenHost, step.ToString(), _takeoverRetryGeneration);
    }

    private async Task RetryTakeoverFullscreenAsync(WebHost host, int generation)
    {
        try
        {
            if (!_browserFsGate.TakeoverArmed(Environment.TickCount64)) // WPF MainWindow.Browser.cs:2952
            { Log.Information("Web takeover fullscreen retry skipped: the takeover is no longer armed"); return; }
            bool gesture = host.CanRetryFullscreenGesture;
            if (!gesture && !host.CanUseTakeoverFullscreenFallback) { Log.Information("Web takeover fullscreen retry skipped: this engine has no gesture retry and no fallback"); return; }
            bool raised = false;
            if (TakeoverFocusForTest is { } focus) focus(host);
            else
            {
                if (TopLevel.GetTopLevel(host) is Window window &&
                    TakeoverFullscreenRetry.ShouldRaiseHost(window.IsVisible, window.WindowState == WindowState.Minimized, window.IsActive))
                {
                    raised = true;
                    if (OperatingSystem.IsWindows()) Platform.Win32Windows.FocusWindow(window);
                    else window.Activate();
                }
                host.FocusPage();
            }
            var top = TopLevel.GetTopLevel(host) as Window;
            Log.Information("Web takeover fullscreen: one retry as {Kind:l} (raised = {Raised}, window visible = {Visible}, minimised = {Minimised}, active = {Active})",
                gesture ? "a user gesture" : "the host fallback", raised, top?.IsVisible, top?.WindowState == WindowState.Minimized, top?.IsActive);
            await TakeoverFocusDelay();
            if (generation != _takeoverRetryGeneration || !ReferenceEquals(host, _takeoverRetryHost) ||
                !_takeoverAsked || Environment.TickCount64 > _takeoverAskUntil ||
                !_browserFsGate.TakeoverArmed(Environment.TickCount64)) // WPF MainWindow.Browser.cs:2965
            {
                Log.Information("Web takeover fullscreen retry dropped after the focus wait: {Why:l}", RetryDropReason(host, generation));
                return;
            }
            if (gesture)
            {
                await host.RetryFullscreenWithGesture(TakeoverFullscreenRetry.EvaluateParams(WebHostTakeover.FullscreenRecheckScript));
                Log.Information("Web takeover fullscreen: gesture re-check sent");
                return;
            }
            await RunTakeoverFullscreenFallbackAsync(host, generation, "no gesture on this engine");
        }
        catch (Exception ex) { Log.Warning("Web takeover fullscreen retry failed: {Error}", ex.Message); }
    }

    /// <summary>The one host fallback (the video stretched by <see cref="WebHostTakeover.FullscreenFallbackScript"/>
    /// in the fullscreen host window). WebKit runs it at once; since preview bug 8 (owner's option A) WebView2 runs
    /// it when the gesture did not land. Its exits are the ordinary ones: Esc, F11 and the page's own Esc relay go
    /// through <see cref="ExitBrowserFullscreenByUser"/>, the end of the video, a takeover stop, Lockdown's end and
    /// panic through <see cref="ExitBrowserPopoutFullscreen"/>, which also runs the page's fallback cleanup.</summary>
    private async Task RunTakeoverFullscreenFallbackAsync(WebHost host, int generation, string trigger)
    {
        try
        {
            _takeoverFallbackTried = true;
            if (_browserFullscreenWindow != null || !ReferenceEquals(host, _browserFullscreenHost))
            { Log.Information("Web takeover fullscreen fallback skipped: {Why:l}", _browserFullscreenWindow != null ? "already fullscreen" : "not the dashboard browser"); return; }
            if (generation != _takeoverRetryGeneration || !ReferenceEquals(host, _takeoverRetryHost) ||
                !_takeoverAsked || Environment.TickCount64 > _takeoverAskUntil || !_browserFsGate.TakeoverArmed(Environment.TickCount64))
            { Log.Information("Web takeover fullscreen fallback skipped: {Why:l}", RetryDropReason(host, generation)); return; }
            Log.Information("Web takeover fullscreen fallback chosen ({Trigger:l}): the host window takes the screen and the page stretches the video", trigger);
            var result = await host.InvokeScriptAsync(WebHostTakeover.FullscreenFallbackScript);
            if (!string.Equals(result?.Trim().Trim('"'), "true", StringComparison.OrdinalIgnoreCase))
            { Log.Information("Web takeover fullscreen fallback refused by the page script (no playable video)"); return; }
            if (generation != _takeoverRetryGeneration || !ReferenceEquals(host, _takeoverRetryHost) ||
                !_takeoverAsked || Environment.TickCount64 > _takeoverAskUntil ||
                !_browserFsGate.TakeoverArmed(Environment.TickCount64) || _browserFullscreenWindow != null)
            {
                Log.Information("Web takeover fullscreen fallback undone: {Why:l}", RetryDropReason(host, generation));
                await host.InvokeScriptAsync(WebHostTakeover.FullscreenFallbackCleanupScript);
                return;
            }
            EnterBrowserFullscreen();
            if (_browserFullscreenWindow == null) await host.InvokeScriptAsync(WebHostTakeover.FullscreenFallbackCleanupScript);
            else _takeoverFallbackSession = _browserFullscreenSession;
            Log.Information("Web takeover fullscreen fallback: host window fullscreen = {Host}", _browserFullscreenWindow != null);
        }
        catch (Exception ex) { Log.Warning("Web takeover fullscreen fallback failed: {Error}", ex.Message); }
    }

    /// <summary>Option A's two triggers on WebView2: the re-check was refused, or the final-state probe found
    /// neither the host window nor the page fullscreen. Only for the takeover still armed on this host.</summary>
    private void TryTakeoverHostFallback(WebHost host, int generation, string trigger, bool pageFullscreen, bool takeoverStopped)
    {
        if (!ReferenceEquals(host, _takeoverRetryHost) || !host.CanRetryFullscreenGesture) return;
        if (!TakeoverFullscreenRetry.ShouldTakeHostFallback(true, _takeoverFallbackTried, _browserFullscreenWindow != null,
                pageFullscreen, takeoverStopped))
        {
            Log.Information("Web takeover fullscreen fallback not taken after {Trigger:l}: {Why:l}", trigger,
                _takeoverFallbackTried ? "already tried for this takeover" : _browserFullscreenWindow != null ? "the host window is fullscreen"
                : pageFullscreen ? "the page is fullscreen" : "the takeover stopped");
            return;
        }
        _ = RunTakeoverFullscreenFallbackAsync(host, generation, trigger);
    }

    private string RetryDropReason(WebHost host, int generation) =>
        generation != _takeoverRetryGeneration ? (_browserFullscreenWindow != null ? "fullscreen entered meanwhile" : "superseded (navigation, stop, end or a new takeover)")
        : !ReferenceEquals(host, _takeoverRetryHost) ? "another browser took the takeover"
        : !_takeoverAsked ? "the ask was cleared"
        : Environment.TickCount64 > _takeoverAskUntil ? "more than five seconds after the ask"
        : !_browserFsGate.TakeoverArmed(Environment.TickCount64) ? "the takeover is no longer armed"
        : _browserFullscreenWindow != null ? "already fullscreen" : "unknown";

    /// <summary>How long after a refusal the final state is read: the focus wait, the re-check and the engine's
    /// fullscreen switch have all landed by then.</summary>
    internal TimeSpan TakeoverFullscreenReportDelay = TimeSpan.FromMilliseconds(1500);
    /// <summary>Tests: how the final-state read is scheduled (a one-shot dispatcher timer in the app).</summary>
    internal Action<Action, TimeSpan> TakeoverReportSchedule = (run, delay) => global::Avalonia.Threading.DispatcherTimer.RunOnce(run, delay);

    /// <summary>Preview bug 8: one Information line with the outcome of a refusal (host window fullscreen or not,
    /// page fullscreen or not, the video's size against the page's window). Read-only: it never asks for or
    /// leaves fullscreen, so Esc, Lockdown's exit and the panic key are untouched.</summary>
    private void ReportTakeoverFullscreenLater(WebHost? host, string step, int generation)
    {
        if (host == null) { Log.Information("Web takeover fullscreen final state ({Step:l}): no browser to read", step); return; }
        TakeoverReportSchedule(() => _ = ReportTakeoverFullscreenAsync(host, step, generation), TakeoverFullscreenReportDelay);
    }

    private async Task ReportTakeoverFullscreenAsync(WebHost host, string step, int generation)
    {
        bool hostFullscreen = _browserFullscreenWindow != null && ReferenceEquals(host, _browserFullscreenHost);
        try
        {
            var state = TakeoverFullscreenRetry.ReadPageState(await host.InvokeScriptAsync(TakeoverFullscreenRetry.StateProbeScript));
            if (state is not { } s)
            {
                Log.Information("Web takeover fullscreen final state ({Step:l}): host window fullscreen = {Host}, page unreadable", step, hostFullscreen);
                return;
            }
            Log.Information("Web takeover fullscreen final state ({Step:l}): host window fullscreen = {Host}, page fullscreen = {Page}, " +
                "video {VideoW}x{VideoH} in window {WindowW}x{WindowH} (fills = {Fills}), page focus = {Focus}, activation = {Activation}, takeover stopped = {Stopped}",
                step, hostFullscreen, s.PageFullscreen, s.VideoWidth, s.VideoHeight, s.WindowWidth, s.WindowHeight, s.VideoFillsWindow,
                s.Focus, s.Activation, s.Stopped);
            // Option A (preview bug 8): nothing is fullscreen 1.5 s after the refusal, so the gesture did not land.
            if (!hostFullscreen && !s.PageFullscreen)
                TryTakeoverHostFallback(host, generation, "probe found nothing fullscreen", s.PageFullscreen, s.Stopped);
        }
        catch (Exception ex) { Log.Information("Web takeover fullscreen final state ({Step:l}): host window fullscreen = {Host}, probe failed: {Error}", step, hostFullscreen, ex.Message); }
    }

    // WPF MainWindow.Browser.cs:906-912 posts fsExit on Esc, F11 or double-click. The fallback never enters page
    // fullscreen, so the page cannot; report it here once, so the takeover hard stop is released (:1199).
    private void ExitBrowserFullscreenByUser()
    {
        bool fallback = _browserFullscreenWindow != null && _takeoverFallbackSession == _browserFullscreenSession;
        ExitBrowserPopoutFullscreen();
        if (fallback) BrowserMediaSession.Shared.OnFullscreenExited();
    }
}
