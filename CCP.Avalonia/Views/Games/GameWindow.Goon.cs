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
        _goonWatch?.Stop();
        _goonWatch = null;
    }
}
