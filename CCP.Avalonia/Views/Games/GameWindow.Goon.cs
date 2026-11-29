using System;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.GoonGame;
using ConditioningControlPanel.Services.Transfer;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Games;

internal sealed partial class GameWindow
{
    // WPF GoonHostService.cs:1667-1782: a live page must keep beating and painting.
    internal static Func<DateTime> GoonUtcNow = () => DateTime.UtcNow;
    // WPF GoonHostService.cs:220,1881-1898: record boot failure and show a warning after closing.
    internal static bool GoonBootFailedThisSession { get; set; }
    internal static Action<Window?, string, string> ShowGoonBootError { get; set; } = DefaultShowGoonBootError;
    private static Views.Dialogs.MessageDialog? _goonBootErrorDialog;
    private DispatcherTimer? _goonWatch;
    private DateTime _goonBeat, _goonPaintMove, _goonTick;
    private long? _goonPaint;
    private bool _goonRetried;
    private static int _goonPanicEpoch;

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
            case "boot-error":
                OnGoonBootError((string?)message["msg"]);
                handled = true;
                break;
        }
    }

    // WPF GoonHostService.cs:60,220,748-750,1881-1898: close the failed window, then warn the user.
    private void OnGoonBootError(string? msg)
    {
        if (_closing) return;
        Log.Warning("GoonHostService: page boot-error: {Msg}", msg);
        GoonBootFailedThisSession = true;
        var epoch = _goonPanicEpoch;
        Close();
        if (epoch != _goonPanicEpoch) return;
        var title = Loc.Get("launcher_game_goon_title");
        var body = Loc.GetF("arcademy_boot_error_body", title, msg ?? string.Empty);
        Window? owner = Windows.LauncherWindow.Instance is { IsVisible: true } launcher ? launcher
            : Windows.MainShellWindow.Current is { IsVisible: true } main ? main
            : null;
        ShowGoonBootError(owner, title, body);
    }

    private static void DefaultShowGoonBootError(Window? owner, string title, string message)
    {
        try
        {
            CloseGoonBootErrorForPanic();
            var dialog = new Views.Dialogs.MessageDialog(title, message, showCancel: false);
            _goonBootErrorDialog = dialog;
            dialog.Closed += (_, _) => { if (ReferenceEquals(_goonBootErrorDialog, dialog)) _goonBootErrorDialog = null; };
            _ = dialog.ShowDialogSafe<bool?>(owner);
        }
        catch (Exception ex) { Diag.Swallowed(ex); }
    }

    private static void CloseGoonBootErrorForPanic()
    {
        var dialog = _goonBootErrorDialog;
        _goonBootErrorDialog = null;
        try { dialog?.Close(); } catch (Exception ex) { Diag.Swallowed(ex); }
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
        var next = LaunchWindow(Spec);
        if (next != null) _goonRetried = next._goonRetried = true;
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
