using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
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
                KickGoonOwnAvatarRefresh();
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
            case "discord-prefs": if (!_closing) OnGoonDiscordPrefs(message); handled = true; break;
            case "discord-link-request": if (!_closing) OnGoonDiscordLinkRequest(); handled = true; break;
            case "rp-state":
                if (!_closing) GoonDiscordPresence.State((string?)message["s"] ?? "", CoreSettings.Current.GoonRichPresence, s => CoreDiscord.Service?.SetGoonActivity(s));
                handled = true; break;
            case "last-opponent-clear": if (!_closing) OnGoonLastOpponentClear(); handled = true; break;
            case "peer-card-req": if (!_closing) OnGoonPeerCardRequest(message); handled = true; break;
            case "discord-open-dm": if (!_closing) OnGoonDiscordOpenDm(message); handled = true; break;
            case "match-result":
                // WPF GoonHostService.cs:784-787: the host writes the record from its own peer card; practice has none.
                if (!_closing && !(message["practice"]?.Type == JTokenType.Boolean && (bool)message["practice"]!)) WriteGoonLastOpponentRecord();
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

    // WPF GoonHostService.cs:512,1205-1273: init carries cache-only discord state and flattened lastOpponent.
    private JObject WithGoonInit(object init) { var f = JObject.FromObject(init); f["discord"] = BuildGoonDiscordBlock(true); return f; }

    private static JObject BuildGoonDiscordBlock(bool includeLastOpponent)
    {
        var s = CoreSettings.Current;
        var d = GoonAvatarCache.OwnDiscord();
        var uri = d.Linked && s.GoonShareAvatar ? GoonAvatarCache.ReadOwnDataUriIfFresh(d.AvatarHash) : null;
        var b = new JObject
        {
            ["avatarState"] = !d.Linked ? "unlinked" : (s.GoonShareAvatar ? "shared" : "off"),
            ["avatarDataUri"] = uri == null ? JValue.CreateNull() : (JToken)uri,
            ["dmShared"] = s.GoonShareDiscordDm,
            ["richPresence"] = s.GoonRichPresence,
            ["seenSharePrompt"] = s.GoonSeenSharePrompt,
        };
        if (includeLastOpponent) b["lastOpponent"] = BuildGoonLastOpponentBlock();
        return b;
    }

    private static JToken BuildGoonLastOpponentBlock()
    {
        try
        {
            var raw = CoreSettings.Current.GoonLastOpponentJson;
            if (string.IsNullOrWhiteSpace(raw)) return JValue.CreateNull();
            var rec = JObject.Parse(raw);
            var name = (string?)rec["name"];
            if (string.IsNullOrWhiteSpace(name)) return JValue.CreateNull();
            var uri = (string?)rec["avatarFile"] == GoonAvatarCache.LastOpponentFile ? GoonAvatarCache.ReadDataUri(GoonAvatarCache.LastOpponentFile) : null;
            return new JObject { ["name"] = name, ["avatarDataUri"] = uri == null ? JValue.CreateNull() : (JToken)uri, ["dm"] = !string.IsNullOrEmpty((string?)rec["dmId"]), ["ts"] = (long?)rec["ts"] ?? 0L };
        }
        catch { return JValue.CreateNull(); }
    }

    private void PostGoonDiscordEcho() { var b = BuildGoonDiscordBlock(false); b["type"] = "discord"; Post(b); }

    // WPF GoonHostService.cs:1290-1306: refresh own avatar off-thread only when linked and sharing.
    private void KickGoonOwnAvatarRefresh()
    {
        if (!CoreSettings.Current.GoonShareAvatar || !GoonAvatarCache.OwnDiscord().Linked) return;
        _ = Task.Run(async () =>
        {
            if (await GoonAvatarCache.RefreshOwnAvatarAsync().ConfigureAwait(false) != null && !_closing)
                Dispatcher.UIThread.Post(() => { if (!_closing) PostGoonDiscordEcho(); });
        });
    }

    // WPF GoonHostService.cs:1313-1371: persist optional toggles, retract presence on off, push shared flags, echo.
    private void OnGoonDiscordPrefs(JObject o)
    {
        try
        {
            static bool? OptBool(JObject obj, string key) => obj[key]?.Type == JTokenType.Boolean ? (bool)obj[key]! : null;
            var s = CoreSettings.Current;
            var (a, dm, rp, seen) = (OptBool(o, "shareAvatar"), OptBool(o, "shareDm"), OptBool(o, "richPresence"), OptBool(o, "seenSharePrompt"));
            var fields = (a.HasValue && s.GoonShareAvatar != a.Value ? SyncBody.Field.GoonShareAvatar : SyncBody.Field.None)
                | (dm.HasValue && s.GoonShareDiscordDm != dm.Value ? SyncBody.Field.GoonShareDm : SyncBody.Field.None);
            GoonDiscordPresence.Prefs(s, a, dm, rp, seen, () => CoreSettings.Save(), act => CoreDiscord.Service?.SetGoonActivity(act), () =>
            {
                if (fields != SyncBody.Field.None) _ = PushGoonPrivacyAsync(fields);
                if (s.GoonShareAvatar) KickGoonOwnAvatarRefresh();
            });
            PostGoonDiscordEcho();
        }
        catch (Exception ex) { Log.Warning("Goon.discord-prefs: {E}", ex.Message); }
    }

    private static async Task PushGoonPrivacyAsync(SyncBody.Field fields)
    {
        try { await Views.Controls.ProfilePrivacyPanel.PushPrivacy(fields).ConfigureAwait(false); }
        catch (Exception ex) { Diag.Swallowed(ex); }
    }

    // WPF GoonHostService.cs:1559-1573: wipe stored last-opponent record and cached image.
    private static void OnGoonLastOpponentClear()
    {
        if (!string.IsNullOrEmpty(CoreSettings.Current.GoonLastOpponentJson)) { CoreSettings.Current.GoonLastOpponentJson = ""; CoreSettings.Save(); }
        GoonAvatarCache.Delete(GoonAvatarCache.LastOpponentFile);
    }

    // WPF GoonHostService.cs:1191-1199: the peer snowflake lives only here, in the record and in the opened URL.
    private string? _goonPeerDmId, _goonPeerName;
    private bool _goonPeerAvatarCached, _goonPeerCardFetched;
    private int _goonPeerCardInFlight;

    /// <summary>Test seam: POST /v2/goon/peercard. Null offline (LobbyWire.DefaultIdentity is null there) or on any failure.</summary>
    internal static Func<string, string, string, Task<JObject?>> GoonPeerCardFetch = FetchGoonPeerCardAsync;

    // WPF GoonHostService.cs:1389-1448: one fetch in flight; a new request forgets the previous peer first.
    private void OnGoonPeerCardRequest(JObject o)
    {
        if (System.Threading.Interlocked.CompareExchange(ref _goonPeerCardInFlight, 1, 0) != 0) return;
        ResetGoonPeerCard();
        var (code, token, role) = (GoonHostRules.SafeShort((string?)o["code"], 32), GoonHostRules.SafeShort((string?)o["token"], 128), GoonHostRules.SafeShort((string?)o["role"], 16));
        _ = Task.Run(async () =>
        {
            JObject? json = null;
            try { json = await GoonPeerCardFetch(code, token, role).ConfigureAwait(false); }
            catch (Exception ex) { Log.Warning("Goon.peer-card-req: {E}", ex.Message); }
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    if (_closing) return;
                    if (json == null) { PostGoonPeerCard(null, null, "error", false, null); return; }
                    var name = (string?)json["name"];
                    _goonPeerName = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
                    var dmId = (string?)json["dm_id"];
                    _goonPeerDmId = GoonHostRules.IsSnowflake(dmId) ? dmId : null;
                    var bytes = GoonAvatarCache.DecodeDataUri((string?)json["avatar"]);
                    _goonPeerAvatarCached = bytes != null && GoonAvatarCache.Write(GoonAvatarCache.PeerFile, bytes);
                    _goonPeerCardFetched = true;
                    PostGoonPeerCard(_goonPeerName, _goonPeerAvatarCached ? GoonAvatarCache.ReadDataUri(GoonAvatarCache.PeerFile) : null,
                        (string?)json["avatar_reason"] ?? "error", _goonPeerDmId != null, (string?)json["ver"]);
                }
                finally { System.Threading.Interlocked.Exchange(ref _goonPeerCardInFlight, 0); }
            });
        });
    }

    // The page learns a dm boolean, never the snowflake.
    private void PostGoonPeerCard(string? name, string? avatarDataUri, string reason, bool dm, string? ver) =>
        Post(new { type = "peer-card", name = name ?? "", avatarDataUri, reason, dm, ver });

    // WPF GoonHostService.cs:1452-1491: 3 s budget, one retry, a non-2xx answer is not retried.
    private static async Task<JObject?> FetchGoonPeerCardAsync(string code, string token, string role)
    {
        var id = Services.Lobby.LobbyWire.DefaultIdentity();
        var baseUrl = Services.Lobby.LobbyWire.DefaultBaseUrl();
        if (id == null || string.IsNullOrEmpty(baseUrl)) return null;
        var body = new JObject { ["unified_id"] = id.Value.UnifiedId, ["code"] = code, ["token"] = token, ["role"] = role }.ToString(Newtonsoft.Json.Formatting.None);
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(3));
                using var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post, baseUrl + "/v2/goon/peercard")
                { Content = new System.Net.Http.StringContent(body, System.Text.Encoding.UTF8, "application/json") };
                req.Headers.Add("X-Auth-Token", id.Value.Token);
                req.Headers.Add("X-Client-Version", CoreReleaseContent.AppVersion);
                using var res = await GoonPeerCardHttp.SendAsync(req, cts.Token).ConfigureAwait(false);
                if (!res.IsSuccessStatusCode) return null;
                return JObject.Parse(await res.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
            }
            catch (Exception ex) { Log.Debug("Goon: peercard attempt {N}/2 failed: {E}", attempt, ex.Message); }
        }
        return null;
    }

    private static readonly System.Net.Http.HttpClient GoonPeerCardHttp = new();

    // WPF GoonHostService.cs:1724-1731: the snowflake must not outlive the window it was fetched for.
    private void ResetGoonPeerCard()
    {
        (_goonPeerDmId, _goonPeerName, _goonPeerAvatarCached, _goonPeerCardFetched) = (null, null, false, false);
        GoonAvatarCache.Delete(GoonAvatarCache.PeerFile);
    }

    // WPF GoonHostService.cs:1530-1556: most recent opponent only, and only what they shared.
    private void WriteGoonLastOpponentRecord()
    {
        try
        {
            if (!_goonPeerCardFetched || string.IsNullOrWhiteSpace(_goonPeerName)) return;
            var file = _goonPeerAvatarCached ? GoonAvatarCache.PromotePeerToLastOpponent() : null;
            if (file == null) GoonAvatarCache.Delete(GoonAvatarCache.LastOpponentFile);
            CoreSettings.Current.GoonLastOpponentJson = new JObject
            {
                ["name"] = _goonPeerName,
                ["dmId"] = _goonPeerDmId == null ? JValue.CreateNull() : (JToken)_goonPeerDmId,
                ["avatarFile"] = file == null ? JValue.CreateNull() : (JToken)file,
                ["ts"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            }.ToString(Newtonsoft.Json.Formatting.None);
            CoreSettings.Save();
        }
        catch (Exception ex) { Log.Warning("Goon.WriteLastOpponentRecord: {E}", ex.Message); }
    }

    // WPF GoonHostService.cs:1594-1630: the id comes from the host's own store (enum only), un-fullscreen, then open.
    private void OnGoonDiscordOpenDm(JObject o)
    {
        var id = (string?)o["which"] switch
        {
            "peer" => _goonPeerDmId,
            "last" => ReadGoonLastOpponentDmId(),
            _ => null,
        };
        if (!GoonHostRules.IsSnowflake(id)) return;
        UnFullscreenGoonForShellOpen();
        GoonOpenExternal("https://discord.com/users/" + id);
    }

    /// <summary>Test seam over the one external opener (the test sandbox refuses discord.com).</summary>
    internal static Func<string, bool> GoonOpenExternal = Platform.ExternalOpener.Open;

    private static string? ReadGoonLastOpponentDmId()
    {
        try
        {
            var raw = CoreSettings.Current.GoonLastOpponentJson;
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var id = (string?)JObject.Parse(raw)["dmId"];
            return GoonHostRules.IsSnowflake(id) ? id : null;
        }
        catch { return null; }
    }

    // WPF GoonHostService.cs:1634-1675: focus Discord tab without starting OAuth, un-fullscreening first.
    private void OnGoonDiscordLinkRequest()
    {
        UnFullscreenGoonForShellOpen();
        var main = Windows.MainShellWindow.Current;
        if (main == null) return;
        if (main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;
        main.Show(); main.Activate(); main.ShowTab("discord");
    }

    private void UnFullscreenGoonForShellOpen()
    {
        if (WindowState != WindowState.FullScreen) return;
        SetPageFullscreen(false);
        Post(new { type = "fullscreen", on = WindowState == WindowState.FullScreen });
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
        try { GoonDiscordPresence.Teardown(s => CoreDiscord.Service?.SetGoonActivity(s)); } catch (Exception ex) { Diag.Swallowed(ex); }
        try { ResetGoonPeerCard(); } catch (Exception ex) { Diag.Swallowed(ex); }
        _goonWatch?.Stop();
        _goonWatch = null;
        DisposeGoonMedia();
    }
}
