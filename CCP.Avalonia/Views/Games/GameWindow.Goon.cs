using System;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Services.GoonGame;
using ConditioningControlPanel.Services.Transfer;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Games;

internal sealed partial class GameWindow
{
    // WPF GoonHostService.cs:1667-1782: a live page must keep beating and painting.
    internal static Func<DateTime> GoonUtcNow = () => DateTime.UtcNow;
    private DispatcherTimer? _goonWatch;
    private DateTime _goonBeat, _goonPaintMove, _goonTick;
    private long? _goonPaint;
    private bool _goonRetried;
    private static int _goonPanicEpoch;
    private Windows.MainShellWindow? _goonDuckPanel;
    private WindowState? _goonDuckedFrom;
    private bool _goonDuckPreference;
    internal static Action<GameWindow>? GoonFocusPageForTests;
    internal Action? GoonActivatePanelForTests;

    private void StartGoonWatch()
    {
        _goonBeat = _goonPaintMove = _goonTick = GoonUtcNow();
        GoonCacheBridge.Attach(PostGoonCache);
        _goonWatch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(GoonHostRules.WatchIntervalSeconds) };
        _goonWatch.Tick += (_, _) => CheckGoonWatch(GoonUtcNow());
        _goonWatch.Start();
    }

    partial void HandleGoonMessage(JObject message, ref bool handled)
    {
        if (HandleGoonInbox(message)) { handled = true; return; }
        switch ((string?)message["type"])
        {
            case "cache-req":
            case "cache-put":
            case "encode-done":
                if (!_closing) GoonCacheBridge.OnMessage(message);
                handled = true;
                break;
            case "ready":
                BootGoonInbox();
                _goonBeat = _goonPaintMove = _goonTick = GoonUtcNow();
                _goonPaint = null;
                break; // the shared ready handler owns init until the Goon init slice lands
            case "heartbeat":
            case "pong":
                var now = GoonUtcNow();
                _goonBeat = now;
                var vis = (string?)message["vis"];
                if (!string.IsNullOrEmpty(vis) && vis != "visible") _goonPaintMove = now;
                else if (message["paint"]?.Type == JTokenType.Integer && long.TryParse(message["paint"]!.ToString(), out var paint) && paint != _goonPaint)
                {
                    _goonPaint = paint;
                    _goonPaintMove = now;
                }
                handled = true;
                break;
        }
    }

    internal void CheckGoonWatch(DateTime now)
    {
        var gap = (now - _goonTick).TotalSeconds;
        _goonTick = now;
        if (_closing || _shellExiting || !IsReady) return;
        var silent = (now - _goonBeat).TotalSeconds;
        if (silent > 20) { RecoverGoon(); return; }
        if (_goonPaint != null)
        {
            var verdict = GoonHostRules.PaintStallVerdict((now - _goonPaintMove).TotalSeconds, gap, 0);
            if (verdict == GoonHostRules.PaintStallCall.UiStalled) _goonPaintMove = now;
            else if (verdict == GoonHostRules.PaintStallCall.Stalled) { RecoverGoon(); return; }
        }
        if (silent > 8) Post(new { type = "ping" });
    }

    private void RecoverGoon()
    {
        var retry = !_goonRetried;
        var epoch = _goonPanicEpoch;
        Close();
        if (!retry || epoch != _goonPanicEpoch) return;
        var next = LaunchWindow(Spec, panel: _goonDuckPanel, duckMainWindow: _goonDuckPreference);
        if (next != null) _goonRetried = next._goonRetried = true;
    }

    // WPF GoonHostService.cs:397-412: plain minimize of a visible, non-minimized panel.
    private void DuckGoonPanel(Windows.MainShellWindow? main, bool duckMainWindow)
    {
        _goonDuckPanel = main;
        _goonDuckPreference = duckMainWindow;
        if (_closing || !duckMainWindow || main == null || !main.IsVisible || main.WindowState == WindowState.Minimized) return;
        try
        {
            var was = main.WindowState;
            main.WindowState = WindowState.Minimized;
            _goonDuckedFrom = was;
            Activate();
            GoonFocusPageForTests?.Invoke(this);
            Web.FocusPage();
            Log.Information("GoonHostService: ducked MainWindow (was {S})", was);
        }
        catch (Exception ex) { Log.Debug("GoonHostService.DuckMainWindow: {E}", ex.Message); }
    }

    private void CancelGoonRestore() => _goonDuckedFrom = null;

    // WPF GoonHostService.cs:417-434,2240: restore only our own duck if the panel is still visible and minimized.
    private void RestoreGoonPanel()
    {
        if (_goonDuckedFrom is not { } was) return;
        _goonDuckedFrom = null;
        try
        {
            var main = _goonDuckPanel ?? Windows.MainShellWindow.Current;
            if (main == null || !main.IsVisible || main.WindowState != WindowState.Minimized) return;
            main.WindowState = was == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
            try
            {
                if (GoonActivatePanelForTests is { } activate) activate();
                else main.Activate();
            }
            catch (Exception ex) { Log.Debug("GoonHostService.RestoreMainWindow: {E}", ex.Message); }
        }
        catch (Exception ex) { Log.Debug("GoonHostService.RestoreMainWindow: {E}", ex.Message); }
    }

    private void PostGoonCache(object frame) => Dispatcher.UIThread.Post(() =>
    {
        if (!_closing) Post(frame);
    });

    private void StopGoonWatch()
    {
        // WPF GoonHostService.cs:2113-2118: a closed match must not strand the queue.
        try { GoonCacheBridge.Detach(); } catch (Exception ex) { Diag.Swallowed(ex); }
        try { TransferCompressionService.Instance.ResumeAfterMatch(); } catch (Exception ex) { Diag.Swallowed(ex); }
        _goonWatch?.Stop();
        _goonWatch = null;
    }
}
