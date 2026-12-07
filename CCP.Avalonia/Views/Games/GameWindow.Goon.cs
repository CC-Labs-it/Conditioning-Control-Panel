using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.Friends;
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
    // WPF GoonHostService.cs:111-112,148-155: waiting room code and host-busy signals for friends invites.
    private static string? _goonRoomCode;
    private static bool _goonPendingAutoHost;
    private static event Action? GoonWindowClosed;
    internal static string? GoonRoomCode => _goonRoomCode;
    internal static event Action? GoonRoomCodeChanged;
    internal static event Action? GoonHostBusy;

    private static GameWindow? LiveGoonWindow() { lock (Open) return Open.FirstOrDefault(w => string.Equals(w.Spec.Id, "goon", StringComparison.OrdinalIgnoreCase) && !w._closing); }

    private static void RaiseSafe(Action? handlers)
    {
        if (handlers == null) return;
        foreach (Action h in handlers.GetInvocationList()) try { h(); } catch (Exception ex) { Diag.Swallowed(ex); }
    }

    // WPF GoonHostService.cs:163-175: ask a live window for a room, else launch with autoHost pending.
    internal static bool LaunchGoonToHost()
    {
        if (LiveGoonWindow() is { } live)
        {
            try { live.Post(new { type = "host-now" }); } catch (Exception ex) { Diag.Swallowed(ex); }
            live.Activate();
            return true;
        }
        _goonPendingAutoHost = true;
        var opened = Launch("goon");
        if (opened == null) _goonPendingAutoHost = false;
        return opened != null;
    }

    // WPF GoonHostService.cs:1169-1174: consume the one-shot autoHost flag on the first init.
    internal static bool TakeGoonPendingAutoHost() { var a = _goonPendingAutoHost; _goonPendingAutoHost = false; return a; }

    // WPF GoonHostService.cs:179-200: reuse a waiting room code, else ask the page and wait for room-code or host-busy.
    internal static async Task<(string? Code, bool Busy)> OpenGoonRoomForInviteAsync(TimeSpan timeout)
    {
        if (!string.IsNullOrEmpty(_goonRoomCode)) return (_goonRoomCode, false);
        var tcs = new TaskCompletionSource<(string?, bool)>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnCode() { var c = _goonRoomCode; if (!string.IsNullOrEmpty(c)) tcs.TrySetResult((c, false)); }
        void OnBusy() => tcs.TrySetResult((null, true));
        void OnClosed() => tcs.TrySetResult((null, false));
        GoonRoomCodeChanged += OnCode; GoonHostBusy += OnBusy; GoonWindowClosed += OnClosed;
        try
        {
            if (!LaunchGoonToHost()) return (null, false);
            if (tcs.Task.IsCompleted) return tcs.Task.Result;
            using var delayCts = new CancellationTokenSource();
            var done = await Task.WhenAny(tcs.Task, Task.Delay(timeout < TimeSpan.Zero ? TimeSpan.Zero : timeout, delayCts.Token)).ConfigureAwait(false);
            delayCts.Cancel();
            return done == tcs.Task ? tcs.Task.Result : (null, false);
        }
        finally { GoonRoomCodeChanged -= OnCode; GoonHostBusy -= OnBusy; GoonWindowClosed -= OnClosed; }
    }

    // WPF GoonHostService.cs:202-216: update room code, friends hosting activity, and listeners.
    private static void SetGoonRoomCode(string? code, bool again)
    {
        if (code == _goonRoomCode && !again) return;
        _goonRoomCode = code;
        try
        {
            if (code != null && LiveGoonWindow() != null) FriendsHead.Service?.EnterActivity(PresenceActivity.GoonHosting);
            else FriendsHead.Service?.LeaveActivity(PresenceActivity.GoonHosting);
        }
        catch (Exception ex) { Diag.Swallowed(ex); }
        RaiseSafe(GoonRoomCodeChanged);
    }
    private Windows.MainShellWindow? _goonDuckPanel;
    private WindowState? _goonDuckedFrom;
    private bool _goonDuckPreference;
    internal static Action<GameWindow>? GoonFocusPageForTests;
    internal Action? GoonActivatePanelForTests;

    private void StartGoonWatch()
    {
        _goonBeat = _goonPaintMove = _goonTick = GoonUtcNow();
        GoonCacheBridge.Attach(PostGoonCache);
        // WPF GoonHostService.cs:340: publish Goon activity while the window is open.
        try { FriendsHead.Service?.EnterActivity(PresenceActivity.Goon); } catch (Exception ex) { Diag.Swallowed(ex); }
        _goonWatch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(GoonHostRules.WatchIntervalSeconds) };
        _goonWatch.Tick += (_, _) => CheckGoonWatch(GoonUtcNow());
        _goonWatch.Start();
    }

    partial void HandleGoonMessage(JObject message, ref bool handled)
    {
        if (HandleGoonMedia(message)) { handled = true; return; }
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
                // WPF GoonHostService.cs:448: a fresh document hosts nothing until it says so.
                SetGoonRoomCode(null, again: false);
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
            case "room-code": // WPF GoonHostService.cs:834-840: waiting room code for friends invite
                if (!_closing)
                {
                    var raw = message["code"]?.Type == JTokenType.String ? (string?)message["code"] : null;
                    var code = string.IsNullOrEmpty(raw) ? null : GoonJoinCode.Normalize(raw);
                    SetGoonRoomCode(code, again: code != null);
                }
                handled = true;
                break;
            case "host-busy": // WPF GoonHostService.cs:841-843: host-now ask landed mid-match
                if (!_closing) RaiseSafe(GoonHostBusy);
                handled = true;
                break;
            case "funnel":
                // WPF GoonHostService.cs:828-830: recap end card counts and opens plan checkout unless exiting or closing.
                FunnelPageMessage.Handle(message, !_closing && !_shellExiting);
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
        // WPF GoonHostService.cs:2113-2118,2228-2235: clear room code, friends presence and match pause on close.
        _goonPendingAutoHost = false;
        SetGoonRoomCode(null, again: false);
        try
        {
            FriendsHead.Service?.LeaveActivity(PresenceActivity.GoonHosting);
            FriendsHead.Service?.LeaveActivity(PresenceActivity.Goon);
        }
        catch (Exception ex) { Diag.Swallowed(ex); }
        RaiseSafe(GoonWindowClosed);
        try { GoonCacheBridge.Detach(); } catch (Exception ex) { Diag.Swallowed(ex); }
        try { TransferCompressionService.Instance.ResumeAfterMatch(); } catch (Exception ex) { Diag.Swallowed(ex); }
        _goonWatch?.Stop();
        _goonWatch = null;
        DisposeGoonMedia();
    }
}
