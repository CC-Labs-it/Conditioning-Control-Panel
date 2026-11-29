using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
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
        var next = LaunchWindow(Spec);
        if (next != null) _goonRetried = next._goonRetried = true;
    }

    private void PostGoonCache(object frame) => Dispatcher.UIThread.Post(() =>
    {
        if (!_closing) Post(frame);
    });

    private void StopGoonWatch()
    {
        // WPF GoonHostService.cs:2113-2118,2217: a closed match must not strand the queue or rich presence.
        try { GoonCacheBridge.Detach(); } catch (Exception ex) { Diag.Swallowed(ex); }
        try { TransferCompressionService.Instance.ResumeAfterMatch(); } catch (Exception ex) { Diag.Swallowed(ex); }
        try { GoonDiscordPresence.Teardown(s => CoreDiscord.Service?.SetGoonActivity(s)); } catch (Exception ex) { Diag.Swallowed(ex); }
        try { ResetGoonPeerCard(); } catch (Exception ex) { Diag.Swallowed(ex); }
        _goonWatch?.Stop();
        _goonWatch = null;
    }
}
