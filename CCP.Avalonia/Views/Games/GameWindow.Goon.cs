// The Goon Game host (WPF ConditioningControlPanel/Services/GoonGame/GoonHostService.cs). The Play door registers
// the page (StartUrl :290); ready answers init, the window mode and the inbox manifest (OnPageReady :426-545);
// the page-driven window mode is applied, echoed and remembered (ApplyHostFullscreen :983, StartFullscreen :300);
// Escape is its pause (MainWindow.xaml.cs:1526-1588); toy cues play on a connected device (:749-756, HookToys
// :2074-2099); a finished match claims Sparkles with its slip (:757-768); the net-post proxy relays /v2/goon/
// only, for the navigation-confirmed page (:1008-1087); stake frames reach the StakeBridge; cache URLs point at
// this head's token-gated loopback. Panic closes it with every other game (PanicSurfaces "games"; WPF
// GameSurfaces.cs:64). From #5489 and #5743.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.GoonGame;
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Services.Stakes;
using ConditioningControlPanel.Services.Transfer;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Games;

internal sealed partial class GameWindow
{
    internal const string GoonId = "goon";

    // WPF GoonHostService.cs:210: one client, a 40 s ceiling for the page's long-polls.
    private static readonly Lazy<HttpClient> GoonHttp = new(() =>
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(40) };
        try { client.DefaultRequestHeaders.UserAgent.ParseAdd("ConditioningControlPanel/" + CoreReleaseContent.AppVersion); }
        catch (Exception ex) { Diag.Swallowed(ex); }
        return client;
    });
    internal static Func<HttpClient> GoonHttpClient = () => GoonHttp.Value;
    private CancellationTokenSource? _goonNet;   // in-flight relays; cancelled on close (panic closes too)

    private static StakeBridge? _goonStakes;
    private static Func<string, Action<JObject>, StakeBridge> _goonStakeBridge = StakeBridge.ForApp;
    /// <summary>Test seam, as <see cref="PbpStakeBridge"/>: setting it drops the cached bridge.</summary>
    internal static Func<string, Action<JObject>, StakeBridge> GoonStakeBridge
    {
        get => _goonStakeBridge;
        set { _goonStakeBridge = value; _goonStakes = null; }
    }
    internal static Task GoonStakePending { get; private set; } = Task.CompletedTask;

    /// <summary>WPF PostStake: a stake frame to the open Goon page; a closed one is a quiet no-op.</summary>
    private static void PostGoonStake(JObject frame) => Dispatcher.UIThread.Post(() => LiveGoonWindow()?.Post(frame));

    // WPF GoonHostService.cs:290: https://ccp.game/goon/index.html. The sign-in door runs first
    // (MainShellWindow.LaunchPlayGoon; WPF MainWindow.PlayTab.cs:65-69); Launch itself has no gate.
    static partial void RegisterGoon(Dictionary<string, Game> games) =>
        games[GoonId] = new(GoonId, "launcher_game_goon_title", "goon/index.html");

    /// <summary>WPF :300: built in the remembered window mode; :315,1773 recover on process crash; :361,2110 UnhookToys on close.</summary>
    private void WireGoon()
    {
        // WPF :300,1789-1792: a recovery relaunch comes back windowed, so a re-wedged page keeps a close button.
        if (CoreSettings.Current.GoonFullscreen && !_goonRecoveryWindowed) WindowState = WindowState.FullScreen;
        Web.BrowserProcessFailed += OnGoonProcessFailed;
        // The toy first, and refused until a window is up again (panic included).
        Closing += (_, _) =>
        {
            Web.BrowserProcessFailed -= OnGoonProcessFailed;
            _goonNet?.Cancel();
            GoonToyCues.Close();
            if (_goonToys != null) _goonToys.ConnectionChanged -= OnGoonToys;
            _goonToys = null;
        };
    }

    // WPF GoonHostService.cs:315,1773: end any sustained toy cue right away, then recover on the UI thread.
    private void OnGoonProcessFailed()
    {
        GoonToyCues.Close();
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                if (_closing) return;
                if (_shellExiting) { Close(); return; }
                RecoverGoon();
            }
            catch (Exception ex) { Log.Warning(ex, "GoonHost: recovery failed"); }
        });
    }

    // WPF HookToys (:2074): cues may play while the window is up, and the page hears a toy connect or drop.
    private HapticService? _goonToys;
    private void HookGoonToys()
    {
        GoonToyCues.Open();
        if (_goonToys != null || CoreHaptics.Service is not { } haptics) return;
        haptics.ConnectionChanged += OnGoonToys;
        _goonToys = haptics;
    }

    private void OnGoonToys(object? sender, bool connected) => Dispatcher.UIThread.Post(() =>
    {
        if (!_closing) Post(new { type = "haptics-state", connected = GoonToyCues.ReadyNow });
    });

    private static bool _goonRecoveryWindowed;

    // WPF GoonHostService.cs:1667-1782: a live page must keep beating and painting.
    internal static Func<DateTime> GoonUtcNow = () => DateTime.UtcNow;
    /// <summary>WPF GoonHostService.cs:1735 VideoDiag.UiStallMs: the app's own UI-thread stall age. Tests hand theirs.</summary>
    internal static Func<long> GoonUiStallMs = () => Platform.VideoDiag.UiStallMs;
    // WPF GoonHostService.cs:220,1881-1898: record boot failure and show a warning after closing.
    internal static bool GoonBootFailedThisSession { get; set; }
    internal static Action<Window?, string, string> ShowGoonBootError { get; set; } = DefaultShowGoonBootError;
    private static Views.Dialogs.MessageDialog? _goonBootErrorDialog;
    private DispatcherTimer? _goonWatch;
    private DateTime _goonBeat, _goonPaintMove, _goonTick;
    private long? _goonPaint;
    private bool _goonRetried;
    private static int _goonPanicEpoch;
    // WPF GoonHostService.cs:110-112,148-158: waiting room code, pending join/auto-host and host-busy signals.
    private static string? _goonRoomCode;
    private static string? _goonPendingJoinCode;
    private static bool _goonPendingAutoHost;
    private static event Action? GoonWindowClosed;
    internal static string? GoonRoomCode => CoreSettings.Current.OfflineMode ? null : _goonRoomCode;
    internal static event Action? GoonRoomCodeChanged;
    internal static event Action? GoonHostBusy;
    internal static bool GoonCanHost => !CoreSettings.Current.OfflineMode && GoonHostRules.HostingAllowed();
    internal static bool GoonJoiningAllowed => !CoreSettings.Current.OfflineMode && GoonHostRules.JoiningAllowed();

    private static GameWindow? LiveGoonWindow() { lock (Open) return Open.FirstOrDefault(w => string.Equals(w.Spec.Id, "goon", StringComparison.OrdinalIgnoreCase) && !w._closing); }
    /// <summary>WPF GoonHostService.IsActive: a Goon window is open (the friends landing copies the code then).</summary>
    internal static bool IsGoonOpen => LiveGoonWindow() != null;

    private static void RaiseSafe(Action? handlers)
    {
        if (handlers == null) return;
        foreach (Action h in handlers.GetInvocationList()) try { h(); } catch (Exception ex) { Diag.Swallowed(ex); }
    }

    // WPF GoonHostService.cs:235-254: launch straight into joining a table code, or post join-code to a live window.
    internal static GameWindow? LaunchGoon(bool duckMainWindow = true, string? joinCode = null, Windows.MainShellWindow? panel = null)
    {
        string? code = null;
        if (joinCode != null)
        {
            if (CoreSettings.Current.OfflineMode) return null;
            code = GoonJoinCode.Normalize(joinCode);
            if (code == null) return null;
        }
        if (LiveGoonWindow() is { } live)
        {
            if (code != null)
            {
                if (live.IsReady)
                {
                    try { live.Post(new { type = "join-code", code }); }
                    catch (Exception ex) { Log.Debug("GoonHostService: join-code post: {E}", ex.Message); }
                }
                else
                {
                    _goonPendingJoinCode = code;
                    _goonPendingAutoHost = false;
                }
            }
            if (live.WindowState == WindowState.Minimized) live.WindowState = WindowState.Normal;
            ActivateAndFocusWeb(live, live.Web);
            return live;
        }
        _goonPendingJoinCode = code;
        _goonPendingAutoHost = false;
        GameWindow? opened;
        try { opened = Launch(GoonId, panel: panel, duckMainWindow: duckMainWindow); }
        catch { _goonPendingJoinCode = null; throw; }
        if (opened == null) _goonPendingJoinCode = null;
        return opened;
    }

    // WPF GoonHostService.cs:163-175: ask a live window for a room, else launch with autoHost pending.
    internal static bool LaunchGoonToHost(bool duckMainWindow = true, Windows.MainShellWindow? panel = null)
    {
        if (CoreSettings.Current.OfflineMode) return false;
        if (LiveGoonWindow() is { } live)
        {
            if (live.IsReady)
            {
                try { live.Post(new { type = "host-now" }); } catch (Exception ex) { Diag.Swallowed(ex); }
            }
            else
            {
                _goonPendingJoinCode = null;
                _goonPendingAutoHost = true;
            }
            if (live.WindowState == WindowState.Minimized) live.WindowState = WindowState.Normal;
            ActivateAndFocusWeb(live, live.Web);
            return true;
        }
        _goonPendingJoinCode = null;
        _goonPendingAutoHost = true;
        GameWindow? opened;
        try { opened = Launch(GoonId, panel: panel, duckMainWindow: duckMainWindow); }
        catch { _goonPendingAutoHost = false; throw; }
        if (opened == null) _goonPendingAutoHost = false;
        return opened != null;
    }

    // WPF GoonHostService.cs:1169-1181: consume the one-shot autoHost and joinCode flags on the first init.
    internal static bool TakeGoonPendingAutoHost() { var a = _goonPendingAutoHost; _goonPendingAutoHost = false; return a; }
    internal static string? TakeGoonPendingJoinCode() { var c = _goonPendingJoinCode; _goonPendingJoinCode = null; return c; }

    // WPF GoonHostService.cs:179-200: reuse a waiting room code, else ask the page and wait for room-code or host-busy.
    internal static async Task<(string? Code, bool Busy)> OpenGoonRoomForInviteAsync(TimeSpan timeout)
    {
        if (CoreSettings.Current.OfflineMode) return (null, false);
        if (GoonRoomCode is { Length: > 0 } existing) return (existing, false);
        var tcs = new TaskCompletionSource<(string?, bool)>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnCode()
        {
            if (CoreSettings.Current.OfflineMode) { tcs.TrySetResult((null, false)); return; }
            var c = _goonRoomCode;
            if (!string.IsNullOrEmpty(c)) tcs.TrySetResult((c, false));
        }
        void OnBusy() => tcs.TrySetResult((null, true));
        void OnClosed() => tcs.TrySetResult((null, false));
        GoonRoomCodeChanged += OnCode; GoonHostBusy += OnBusy; GoonWindowClosed += OnClosed;
        try
        {
            if (!LaunchGoonToHost()) return (null, false);
            if (tcs.Task.IsCompleted) return CoreSettings.Current.OfflineMode ? (null, false) : tcs.Task.Result;
            using var delayCts = new CancellationTokenSource();
            var done = await Task.WhenAny(tcs.Task, Task.Delay(timeout < TimeSpan.Zero ? TimeSpan.Zero : timeout, delayCts.Token)).ConfigureAwait(false);
            delayCts.Cancel();
            return done == tcs.Task && !CoreSettings.Current.OfflineMode ? tcs.Task.Result : (null, false);
        }
        finally { GoonRoomCodeChanged -= OnCode; GoonHostBusy -= OnBusy; GoonWindowClosed -= OnClosed; }
    }

    // WPF GoonHostService.cs:202-216: update room code, friends hosting activity, and listeners.
    private static void SetGoonRoomCode(string? code, bool again)
    {
        if (CoreSettings.Current.OfflineMode) code = null;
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

    private static void ClearGoonPendingForPanic()
    {
        _goonPendingJoinCode = null;
        _goonPendingAutoHost = false;
        SetGoonRoomCode(null, again: false);
        RaiseSafe(GoonWindowClosed);
    }
    private Windows.MainShellWindow? _goonDuckPanel;
    private WindowState? _goonDuckedFrom;
    private bool _goonDuckPreference;
    internal static Action<GameWindow>? GoonFocusPageForTests;
    internal Action? GoonActivatePanelForTests;

    /// <summary>WPF GoonHostService.cs:256-263: the cache folders, the index and the two compression workers, then the
    /// plan refresh at once rather than on the page's cache hello, so the first match after a cold start already has its
    /// sendable list. Idempotent; a seam for tests.</summary>
    internal static Action GoonTransferCacheStart = () =>
    {
        try
        {
            ConditioningControlPanel.Services.Transfer.TransferCacheStore.Instance.EnsureRoot();
            TransferCompressionService.Instance.Initialize();
            _ = System.Threading.Tasks.Task.Run(() => TransferCompressionService.Instance.RefreshAsync());
        }
        catch (Exception ex) { Serilog.Log.Warning("Goon: transfer cache init: {E}", ex.Message); }
    };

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
        if (StakeBridge.Handles((string?)message["type"]))
        {
            if (!_closing) { _goonStakes ??= GoonStakeBridge(GoonId, PostGoonStake); GoonStakePending = _goonStakes.Handle(message); }
            handled = true;
            return;
        }
        switch ((string?)message["type"])
        {
            case "cache-req":
            case "cache-put":
            case "encode-done":
                if (!_closing) GoonCacheBridge.OnMessage(message);
                handled = true;
                break;
            case "ready":
                handled = true;
                if (_closing) break;   // a late ready must not open the toy cues again (WPF: _host is gone)
                BootGoonInbox();
                // WPF GoonHostService.cs:448: a fresh document hosts nothing until it says so.
                SetGoonRoomCode(null, again: false);
                KickGoonOwnAvatarRefresh();
                _goonBeat = _goonPaintMove = _goonTick = GoonUtcNow();
                _goonPaint = null;
                IsReady = true;
                HookGoonToys();
                try { ActivateAndFocusWeb(this, Web); } catch (Exception ex) { Log.Debug("[Game] goon focus: {E}", ex.Message); }   // WPF GoonHostService.cs:438 FocusWeb
                Post(InitMessage());   // BootGoonInbox posts the manifest with the inbox once its walk ends (WPF :519)
                Post(new { type = "fullscreen", on = WindowState == WindowState.FullScreen });
                if (_goonOptIn && !CoreSettings.Current.OfflineMode) StartGoonMedia();   // WPF StartOnlineMediaFromSettings: a page reload keeps this window's pick
                break;
            case "fullscreen-set":
                SetGoonFullscreen(message["on"]?.Type == JTokenType.Boolean && (bool)message["on"]!);
                handled = true;
                break;
            case "toy-pattern":
                // WPF :761: clamped to the cap the page sends; the player's master cap applies in the mixer.
                GoonToyCues.OnPattern(message);
                handled = true;
                break;
            case "toy-stop":
                GoonToyCues.Stop();
                handled = true;
                break;
            case "open-prime":
                // WPF :825: the Prime sheet and recap send the player to the app's own refusal and upgrade path.
                if (!_closing && !_shellExiting) TierGate.DemandPremium(Loc.Get("launcher_game_goon_title"));
                handled = true;
                break;
            case "net-post":
                if (!_closing) RelayGoonPost(message);
                handled = true;
                break;
            case "share-card":
                if (!_closing) GoonSharePending = ShareGoonCard(message);
                handled = true;
                break;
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
                    if (CoreSettings.Current.OfflineMode)
                    {
                        SetGoonRoomCode(null, again: true);
                    }
                    else
                    {
                        var raw = message["code"]?.Type == JTokenType.String ? (string?)message["code"] : null;
                        var code = string.IsNullOrEmpty(raw) ? null : GoonJoinCode.Normalize(raw);
                        SetGoonRoomCode(code, again: code != null);
                    }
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
                // WPF GoonHostService.cs:769-784: a duel claims online with its room code, practice claims practice, a
                // leave or mercy claims nothing; the slip goes to the page. The host writes the record from its own
                // peer card; practice has none.
                DeliverSparkles(ConditioningControlPanel.Services.Sparkles.Claims.SparklesPageResults.Send(
                    ConditioningControlPanel.Services.Sparkles.Claims.SparklesPageResults.Goon(message), SparklesHead.Service));
                if (!_closing && !(message["practice"]?.Type == JTokenType.Boolean && (bool)message["practice"]!)) WriteGoonLastOpponentRecord();
                handled = true;
                break;
        }
    }

    // WPF GoonHostService.cs:60,220,748-750,1881-1898: close the failed window, then warn the user.
    private void OnGoonBootError(string? msg)
    {
        if (_closing) return;
        Log.Warning("GoonHostService: page boot-error: {Msg}", Controls.WebHost.CutPageLog(msg));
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
            var dialog = new Views.Dialogs.MessageDialog(title, message, showCancel: false, icon: Views.Dialogs.MessageIcon.Warning);   // WPF GoonHostService.cs:1808 OK + Warning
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
        if (CoreSettings.Current.OfflineMode || !CoreSettings.Current.GoonShareAvatar || !GoonAvatarCache.OwnDiscord().Linked) return;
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

    private static readonly System.Net.Http.HttpClient GoonPeerCardHttp = new(new global::ConditioningControlPanel.Services.AccountTransport());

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
        // WPF :1716-1718: a page that stopped beating cannot send toy-stop, so its cue ends long before recovery.
        if (silent > 6) GoonToyCues.Stop();
        if (silent > 20) { RecoverGoon(); return; }
        if (_goonPaint != null)
        {
            // WPF :1735: a stalled UI thread held the heartbeats back, so the frozen figure restarts instead of recovering.
            var verdict = GoonHostRules.PaintStallVerdict((now - _goonPaintMove).TotalSeconds, gap, GoonUiStallMs());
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
        GameWindow? next = null;
        _goonRecoveryWindowed = true;
        try { next = LaunchWindow(Spec, panel: _goonDuckPanel, duckMainWindow: _goonDuckPreference); }
        catch (Exception ex) { Log.Warning(ex, "GoonHost: recovery relaunch failed"); }
        finally { _goonRecoveryWindowed = false; }
        if (next != null) _goonRetried = next._goonRetried = true;
    }

    // WPF GoonHostService.cs:1008-1087. The account token rides only to the proxy's /v2/goon/ routes, and
    // only for a ready page on a navigation-confirmed Goon document (OnPageMessage already drops any
    // other document). A reply reaches only the document that asked; close and panic cancel the request.
    private void RelayGoonPost(JObject message)
    {
        if (!IsReady || !_goonNavigationConfirmed) return;
        var id = (string?)message["id"] ?? "";
        var generation = Volatile.Read(ref _goonInboxGeneration);
        void Reply(int status, string body) => Dispatcher.UIThread.Post(() =>
        {
            if (!_closing && generation == Volatile.Read(ref _goonInboxGeneration))
                Post(new { type = "net-post-result", id, status, body });
        });
        if (CoreSettings.Current.OfflineMode)
        {
            Reply(0, "");
            return;
        }
        if (!HostNetPathRule.TryBuild(GoonSignalingClient.ProxyBaseUrl, (string?)message["path"], "/v2/goon/", out var target) || target == null)
        {
            Reply(0, "forbidden_path");
            return;
        }
        var body = message["body"]?.Type == JTokenType.String ? (string?)message["body"] ?? ""
            : message["body"]?.ToString(Newtonsoft.Json.Formatting.None) ?? "";
        var token = PbpAuthToken();
        var ct = (_goonNet ??= new CancellationTokenSource()).Token;
        _ = Task.Run(async () =>
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, target) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                if (token.Length > 0) request.Headers.Add("X-Auth-Token", token);
                request.Headers.Add("X-Client-Version", CoreReleaseContent.AppVersion);
                using var response = await GoonHttpClient().SendAsync(request, ct).ConfigureAwait(false);
                var result = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                MergedAccountRecovery.TryHandle((int)response.StatusCode, result);   // contract D
                Reply((int)response.StatusCode, result);
            }
            catch (Exception ex) { Log.Debug("[Goon] net-post failed: {E}", ex.Message); Reply(0, ""); }
        }, ct);
    }

    /// <summary>WPF ApplyHostFullscreen (:983): apply, echo the real state, remember it.</summary>
    internal void SetGoonFullscreen(bool on)
    {
        if (_closing) return;
        SetPageFullscreen(on);
        bool now = WindowState == WindowState.FullScreen;
        Post(new { type = "fullscreen", on = now });
        if (CoreSettings.Current.GoonFullscreen == now) return;
        CoreSettings.Current.GoonFullscreen = now;
        CoreSettings.Save();
    }

    /// <summary>WPF OnPageReady init (:455-512). The token goes only to a navigation-confirmed Goon document.</summary>
    private object GoonInitMessage()
    {
        var settings = CoreSettings.Current;
        var consent = new ConsentSheetMsg();   // the engine's own defaults
        var pendingJoinCode = TakeGoonPendingJoinCode();
        var pendingAutoHost = TakeGoonPendingAutoHost();
        return new
        {
            type = "init",
            protocol = GoonConsts.ProtocolVersion,
            lang = settings.Language ?? "en",
            solo = !CoreAccount.IsLoggedIn,
            identity = new
            {
                unifiedId = CoreAccount.UnifiedUserId ?? "",
                // WPF SafeDisplayName (:1111): the leaderboard name, never the provider's.
                displayName = string.IsNullOrWhiteSpace(settings.UserDisplayName) ? "Player" : settings.UserDisplayName,
                appVersion = CoreReleaseContent.AppVersion,
            },
            net = new { serverBase = GoonSignalingClient.ProxyBaseUrl, authToken = _goonNavigationConfirmed && !settings.OfflineMode ? PbpAuthToken() : "", viaHost = true },
            caps = new
            {
                haptics = GoonToyCues.ReadyNow,
                brainDrain = true,
                spiral = true,
                camera = false,
                video = true,
                mediaTransfer = !settings.OfflineMode && GoonHostRules.TransferAllowed(),
                canHost = !settings.OfflineMode && GoonHostRules.HostingAllowed(),
                canJoin = !settings.OfflineMode && GoonHostRules.JoiningAllowed(),
                // No assetCache cap, as WPF :466-479: the compression service runs (GoonTransferCacheStart), so the page's
                // Assets screen treats its cache as on (goon/ui/assetsStore.js:1603).
            },
            joinCode = settings.OfflineMode ? "" : (pendingJoinCode ?? ""),   // WPF :494, spent on the first init
            autoHost = !settings.OfflineMode && pendingAutoHost,              // WPF :496, spent on the first init
            consent = new { liveDurationSec = consent.LiveDurationSec, toyCap = consent.ToyCap, payloadMinGapMs = consent.PayloadMinGapMs },
            fullscreen = WindowState == WindowState.FullScreen,
            plans = ConditioningControlPanel.Services.Vault.PlanCatalog.ToWire(ConditioningControlPanel.Services.Vault.PlanCatalog.Current),
            media = GoonMediaBlock(),
        };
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

    // WPF's ccp.assets and ccp.cache virtual hosts become this window's token-gated loopback URLs (#5743).
    internal void PostGoonCache(object frame) => Dispatcher.UIThread.Post(() =>
    {
        if (_closing || _server == null) return;
        var json = JObject.FromObject(frame);
        foreach (var value in json.Descendants().OfType<JValue>())
        {
            if (value.Value is not string url) continue;
            if (url.StartsWith("https://ccp.assets/", StringComparison.Ordinal))
                value.Value = _server.Url(WebAssetServer.AssetsPrefix + url["https://ccp.assets/".Length..]);
            else if (url.StartsWith("https://ccp.cache/", StringComparison.Ordinal))
                value.Value = _server.Url("__goon_cache__/" + url["https://ccp.cache/".Length..]);
        }
        Post(json);
    });

    private void StopGoonWatch()
    {
        // WPF GoonHostService.cs:2113-2118,2228-2235: clear room code, pending launch flags, friends presence and match pause on close.
        _goonPendingJoinCode = null;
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
