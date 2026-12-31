using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.BackRoom;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Games;

internal sealed partial class GameWindow
{
    internal const string BackRoomId = "backroom";
    internal static Action RequestBackRoomSignIn = () => Windows.MainShellWindow.Current?.RequestBackRoomSignIn();
    internal static Func<Action<int>, IBackRoomRelay> BackRoomRelay = adopt =>
    {
        var account = FriendsHead.Identity()?.UnifiedId;
        (string UnifiedId, string Token)? Identity()
        {
            var current = FriendsHead.Identity();
            return current?.UnifiedId == account ? current : null;
        }
        var url = FriendsHead.BaseUrl(Environment.GetEnvironmentVariable("CCP_USERDATA_DIR"),
            Environment.GetEnvironmentVariable(V2PurchaseHead.EnvVar));
        return url == null ? new OfflineRoomRelay() : new BackRoomApi(null, Identity,
            sp => { if (Identity() != null) adopt(sp); }, PrizeOwnership.ApplySnapshot, url);
    };
    // WPF BackRoomHostService.cs:26,312-318: free room with one account gate.
    static partial void RegisterBackRoom(Dictionary<string, Game> games)
    {
        games[BackRoomId] = new(BackRoomId, "play_backroom_title", "backroom/index.html", BackRoomGate);
        // WPF App.xaml.cs:3148: the room page's end-card funnel message (Core BackRoomBridge, contract C10) counts and
        // opens a plan's checkout through the one funnel path; unseeded, the bridge drops it.
        BackRoomBridge.FunnelMessage ??= (m, mayOpen) => FunnelPageMessage.Handle(m, mayOpen);
    }
    partial void HandleBackRoomMessage(JObject message, ref bool handled)
    {
        HandleBackRoom(message);
        handled = true;
    }
    // WPF BackRoomHostService.cs:312-318. No paid tier gate.
    private static bool BackRoomGate()
    {
        if (FriendsHead.Identity() != null) return true;
        RequestBackRoomSignIn();
        return false;
    }
    /// <summary>The spoken word for a page (WPF BackRoomHostService.Voice, :231): true = the Breakout page, which reads
    /// its own subliminal level. Tests swap it.</summary>
    internal static Func<bool, IBackRoomVoice> RoomVoiceFactory = breakout => new BackRoomVoice(breakout);
    internal static Func<DateTime> BackRoomUtcNow = () => DateTime.UtcNow;
    private bool _roomPanicSuspended, _roomMinimised;
    private DateTime _roomLastPanicUtc;
    // WPF MainWindow.xaml.cs:1742-1747 and BackRoomHostService.cs:553-570.
    // Only the legacy key ladder calls here; Stop everything still closes every game.
    internal static bool TryBackRoomPanic()
    {
        GameWindow? room;
        lock (Open) room = Open.FirstOrDefault(w => w.Spec.Id == BackRoomId);
        if (room?._room == null) return false;
        var now = BackRoomUtcNow();
        bool second = room._roomPanicSuspended && now - room._roomLastPanicUtc <= TimeSpan.FromSeconds(2);
        room._roomLastPanicUtc = now;
        room._roomPanicSuspended = !second;
        if (second)
        {
            room._shellExiting = true;
            if (room.IsReady) room._room.RequestClose("panic");
            else room.Close();
        }
        else room._room.Suspend(true, "panic");
        return true;
    }
    // WPF BackRoomHostService.cs:581-585: activation after the two-second window wakes the room.
    private void ResumeBackRoomAfterPanic()
    {
        if (!_roomPanicSuspended || BackRoomUtcNow() - _roomLastPanicUtc <= TimeSpan.FromSeconds(2)) return;
        _roomPanicSuspended = false;
        _room?.Suspend(false, "panic");
    }
    /// <summary>WPF BackRoomHostService.cs:435 <c>NoteEvent = key => App.FeatureDayLog?.Note(key)</c>. Tests replace it.</summary>
    internal static Action<string> RoomNoteEvent { get; set; } = key => App.FeatureDayLog?.Note(key);
    /// <summary>WPF BackRoomHostService.cs:437 <c>Haptic = BackRoomHapticDirector.OnHaptic</c>. Tests replace it.</summary>
    internal static Action<BackRoomHaptic> RoomHaptic { get; set; } = ConditioningControlPanel.Services.Haptics.BackRoomHapticDirector.OnHaptic;
    /// <summary>WPF BackRoomHostService.Media (<c>new BackRoomMedia(LexOrFallback)</c>): the player's own animated pictures
    /// and the warm Scrolller clip pool, with the bundled loops as the floor. Built per window because its urls go through
    /// this window's loopback server. Tests replace it.</summary>
    internal static Func<GameWindow, IBackRoomMedia> RoomMediaFactory = w => ConditioningControlPanel.Avalonia.Views.BackRoom.RoomMediaFeed.Live(
        rel => w._server!.AssetUrl(rel), rel => w._server!.Url(rel));
    private IBackRoomMedia? _roomMedia;
    private bool _roomLastFullBreakout;
    private BackRoomBridge? _room;
    private AppSettings? _roomSettings;
    private SettingsService? _roomService;
    private string? _roomAccount;
    // WPF BackRoomHostService.cs:399-447. Reuse protocol validation, deadlines and close watchdog.
    private void OpenBackRoom()
    {
        _roomAccount = FriendsHead.Identity()?.UnifiedId;
        _roomMedia = RoomMediaFactory(this);
        // WPF Launch (:343): start filling the remote picture pool now, so the first wall is the one the player asked for.
        // A local-only room makes this a no-op; a pool still warm from the last visit is kept and dealt from at once.
        try { _roomMedia.WarmForRoomOpen(); } catch (Exception ex) { Log.Debug("BackRoom: warm: {E}", ex.Message); }
        _room = new BackRoomBridge(new BackRoomBridge.Deps
        {
            // WPF BackRoomHostService.cs:424,750-755: inline on the UI thread, else marshalled.
            Post = message =>
            {
                if (Dispatcher.UIThread.CheckAccess()) { if (!_closing) Post(message); }
                else Dispatcher.UIThread.Post(() => { if (!_closing) Post(message); });
            },
            Relay = BackRoomRelay(sp => _room?.AdoptSp(sp, SameRoomAccount)),
            // WPF BackRoomHostService.cs:429 Fx = Fx: picture washes, GIF rain and station subliminals.
            Fx = HubRoomEffects,
            // WPF :431 Voice = Voice: the spoken word, recorded clips only, at the room's own subliminal level.
            Voice = RoomVoiceFactory(false),
            Media = _roomMedia,
            BuildInit = BackRoomInit,
            SlotLanded = ChasterHead.SlotLanded,
            // WPF BackRoomHostService.cs:435-437: a station opening is a feature-day event (e_backroom_<station>), and
            // a station's flat pulses reach the toy (10.23; the director gates on the haptics settings).
            NoteEvent = key => RoomNoteEvent(key),
            Haptic = pulse => RoomHaptic(pulse),
            CloseWindow = () => { if (!_closing) Close(); },
            Schedule = (delay, action) =>
            {
                var timer = DispatcherTimer.RunOnce(action, delay);
                return timer.Dispose;
            },
            OnUi = action => Dispatcher.UIThread.Post(action),
            OffUi = action => Task.Run(action),
            // WPF :441: the room's balance goes through the Sparkles ledger, tagged as the Back Room's.
            SetSp = sp => { if (SameRoomAccount()) ConditioningControlPanel.Services.Prizes.SparklesLedger.Write(CoreSettings.Current, sp, ConditioningControlPanel.Services.Prizes.SparkleSource.BackRoom); },
            SetOption = option => Dispatcher.UIThread.Post(() => ApplyBackRoomOption(option)),
            Log = msg => Serilog.Log.Debug("BackRoom: {Msg}", msg),   // WPF :445
        });
        _roomService = CoreSettings.Service;
        if (_roomService != null) _roomService.CurrentReplaced += ReplaceRoomSettings;
        ReplaceRoomSettings();
    }
    private bool SameRoomAccount() => !_closing && _roomAccount != null && FriendsHead.Identity()?.UnifiedId == _roomAccount;
    private void ReplaceRoomSettings()
    {
        if (_roomSettings != null) _roomSettings.PropertyChanged -= RoomSettingChanged;
        _roomSettings = CoreSettings.Current;
        _roomSettings.PropertyChanged += RoomSettingChanged;
        if (IsReady)
        {
            _room?.PushSettings(BackRoomSettings("settings"));
            _room?.OnSpChanged(CoreSettings.Current.SkillPoints, "sync");
        }
    }
    // WPF BackRoomHostService.cs:796-816: external balance and settings changes reach an open room.
    private void RoomSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        // WPF :799: an account change re-reads Breakout access (the in-room station's demo or full game).
        if (e.PropertyName == nameof(AppSettings.UnifiedId) && IsReady && !_closing) PushRoomBreakoutAccess();
        // WPF BackRoomHostService.cs:367-380 keeps the room open on an account change; writes stay pinned.
        if (!SameRoomAccount() || !IsReady) return;
        if (e.PropertyName == nameof(AppSettings.SkillPoints))
            _room?.OnSpChanged(CoreSettings.Current.SkillPoints, "settings");
        else if (e.PropertyName != null && BackRoomWire.SettingsFrameProperties.Contains(e.PropertyName))
            _room?.PushSettings(BackRoomSettings("settings"));
        // WPF :806-815: the pool is keyed to a source and a niche selection; a change (or consent withdrawn) drains
        // it so the re-deal the frame above asks for gets new pictures, not the old ones again.
        if (e.PropertyName != null && BackRoomWire.RepoolProperties.Contains(e.PropertyName))
        {
            try { _roomMedia?.ReleaseWarmPool(); _roomMedia?.WarmForRoomOpen(); }
            catch (Exception ex) { Log.Debug("BackRoom: repool: {E}", ex.Message); }
        }
    }

    // WPF PushBreakoutAccess (:847): a settings frame only when full access actually moved.
    private void PushRoomBreakoutAccess()
    {
        if (_room == null) return;
        if (FullBreakoutAllowedSafe() == _roomLastFullBreakout) return;
        _room.PushSettings(BackRoomSettings("settings"));
    }
    private void DisposeBackRoom()
    {
        if (_roomService != null) _roomService.CurrentReplaced -= ReplaceRoomSettings;
        if (_roomSettings != null) _roomSettings.PropertyChanged -= RoomSettingChanged;
        _room?.CloseNow();
        _room = null;
    }
    private void HandleBackRoom(JObject message)
    {
        if ((string?)message["type"] == "ready") { IsReady = true; _room?.OnReady(); }
        else if ((string?)message["type"] == "boot-error") Close();
        else if ((string?)message["type"] == "game-open") OpenRaceFromRoom(message);
        else if (IsCounterRequest(message, out var tab)) OpenRoomCounter(tab);
        else if (message["type"]?.Type == JTokenType.String && (string?)message["type"] == "breakout-wall")
        {
            // WPF BackRoomHostService.cs:514-519 (Sparkles B1): one medal per wall the in-room Breakout station clears;
            // the results slip lands over the play field when the receipt comes in.
            DeliverSparkles(ConditioningControlPanel.Services.Sparkles.Claims.SparklesPageResults.Send(
                ConditioningControlPanel.Services.Sparkles.Claims.SparklesPageResults.BreakoutWall(message), SparklesHead.Service));
        }
        else _room?.Handle(message);
    }

    // ============================ the Prize Counter door (WPF BackRoomHostService.cs:453-511) ============================

    /// <summary>The Prize Counter is open over this room (contract 1); the room is suspended under it.</summary>
    private bool _roomCounterOpen;

    /// <summary>WPF PrizeCounterHostService.TryReadOpenRequest (:68): the page's <c>open-prize-counter</c> from a game door,
    /// with the tab as the counter knows it.</summary>
    internal static bool IsCounterRequest(JObject message, out string? tab)
    {
        tab = null;
        if (message["type"]?.Type != JTokenType.String || (string?)message["type"] != "open-prize-counter") return false;
        var from = message["from"]?.Type == JTokenType.String ? ((string?)message["from"])?.Trim() : null;
        if (from == null || Array.IndexOf(ConditioningControlPanel.Services.PrizeCounter.PrizeCounterRules.GameDoors, from) < 0) return false;
        tab = ConditioningControlPanel.Services.PrizeCounter.PrizeCounterRules.CounterTab(message["tab"]?.Type == JTokenType.String ? (string?)message["tab"] : null);
        return true;
    }

    /// <summary>WPF CounterReturn (:461): the room resumes unless a panic press holds it (or the counter went on panic or
    /// app exit), and takes the focus back only on a plain back (a Wear leaves it with whoever wears).</summary>
    internal static (bool Resume, bool Focus) RoomCounterReturn(string reason, bool panicSuspended)
    {
        bool calm = reason != ConditioningControlPanel.Services.PrizeCounter.PrizeCounterRules.ClosePanic
            && reason != ConditioningControlPanel.Services.PrizeCounter.PrizeCounterRules.CloseAppExit;
        return (calm && !panicSuspended,
            calm && !panicSuspended && reason != ConditioningControlPanel.Services.PrizeCounter.PrizeCounterRules.CloseWear);
    }

    /// <summary>WPF OpenCounter (:471): walking to the counter + E suspends the room and opens the counter for
    /// <c>backroom</c> on the Back Room tab; its close resumes the room.</summary>
    private void OpenRoomCounter(string? tab)
    {
        if (_room is not { } room || _closing) return;
        if (!_roomCounterOpen)
        {
            _roomCounterOpen = true;
            room.Suspend(true, "counter");
        }
        Log.Information("BackRoom: the Prize Counter door on {Tab}", tab ?? "backroom");
        LaunchPrizeCounter("backroom", tab ?? "backroom", reason => Dispatcher.UIThread.Post(() => OnRoomCounterClosed(reason, room)));
    }

    /// <summary>WPF OnCounterClosed (:487): the room comes back, re-reads what the account owns (<c>owned {grants}</c>,
    /// contract 1) and takes the keyboard back so Escape is the room's again.</summary>
    private void OnRoomCounterClosed(string reason, BackRoomBridge room)
    {
        if (!_roomCounterOpen) return;
        _roomCounterOpen = false;
        if (_closing || !ReferenceEquals(room, _room)) return;
        var (resume, focus) = RoomCounterReturn(reason, _roomPanicSuspended);
        if (resume && !_roomMinimised) room.Suspend(false, "counter");
        Post(new { type = "owned", grants = RoomGrants() });
        if (focus)
        {
            // Now, and once more after the close settles: the activation goes to the owner as the counter goes, and
            // Escape must reach the room again.
            FocusRoom();
            Dispatcher.UIThread.Post(() => { if (!_closing && !_roomCounterOpen && ReferenceEquals(room, _room)) FocusRoom(); }, DispatcherPriority.Background);
        }
        Log.Information("BackRoom: Prize Counter closed ({Reason}), room {State}", reason, resume ? "resumed" : "held");
    }

    /// <summary>What the account owns now (settable for tests; the ownership service may be down in a sandbox).</summary>
    internal static Func<string[]> RoomGrants = () =>
    {
        try { return PrizeOwnership.Grants; }
        catch (Exception ex) { Log.Debug("BackRoom: grants read: {E}", ex.Message); return Array.Empty<string>(); }
    };

    private void FocusRoom()
    {
        // WPF :499-501 _host.FocusWeb(): activate, then the keyboard to the page itself (FocusPage, never the UserControl).
        try { ActivateAndFocusWeb(this, Web); } catch (Exception ex) { Log.Debug("BackRoom: focus after the counter: {E}", ex.Message); }
    }

    /// <summary>WPF OnWindowActivated (:641): the counter window and the room are siblings, so a click on the held room
    /// raised it over the counter; the counter owns the room until it closes. Otherwise a late activation wakes a
    /// panic-held room.</summary>
    private void OnBackRoomActivated()
    {
        // The sheet over the room keeps the keyboard while it is down (WPF BringForward covers both surfaces).
        if (_roomCounterOpen && ReferenceEquals(PrizeSheetHost.OpenGame?.Window, this))
        {
            Dispatcher.UIThread.Post(() => { if (_roomCounterOpen) PrizeSheetHost.BringForward(); }, DispatcherPriority.Background);
            return;
        }
        if (_roomCounterOpen && !PrizeSheetHost.IsOpen && OpenCounterWindow() is { } counter)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_roomCounterOpen || !counter.IsVisible || counter._closing) return;
                try { counter.Activate(); } catch (Exception ex) { Log.Debug("BackRoom: counter forward: {E}", ex.Message); }
            }, DispatcherPriority.Background);
            return;
        }
        ResumeBackRoomAfterPanic();
    }

    /// <summary>WPF OnWindowStateChanged (:630): minimise holds the room; a restore under an open counter keeps it held
    /// (the counter's close resumes it).</summary>
    private void OnBackRoomMinimised(bool min)
    {
        if (min == _roomMinimised) return;
        _roomMinimised = min;
        if (!min && _roomCounterOpen) return;
        _room?.Suspend(min, "minimise");
    }
    // WPF BackRoomHostService.cs:523-538: always answer, or the portal holds the room's scene.
    private void OpenRaceFromRoom(JObject message)
    {
        if ((string?)message["game"] != "race") return;
        if (GlassroadLocked())
        {
            Post(new { type = "game-open-result", game = "race", ok = false, reason = "prime" });
            GlassroadGate();
            return;
        }
        Post(new { type = "game-open-result", game = "race", ok = false, reason = "elsewhere" });
        Launch(GlassroadId);
    }
    // WPF BackRoomHostService.cs:590-648. No token or server URL is sent to the page.
    private object BackRoomInit()
    {
        var s = CoreSettings.Current;
        _roomLastFullBreakout = FullBreakoutAllowedSafe();
        return RoomInitWire(s, _roomLastFullBreakout, LocalizationManager.Instance.CurrentLanguage,
            Lex(LocalizationManager.Instance.KeysWithPrefix("br_")), RoomPlans(), RoomBubbleSkin(), RoomRacingTracks());
    }

    private object BackRoomSettings(string type)
    {
        _roomLastFullBreakout = FullBreakoutAllowedSafe();
        return RoomSettingsWire(type, CoreSettings.Current, _roomLastFullBreakout, RoomBubbleSkin());
    }

    /// <summary>WPF BuildInit (:659-693), field for field. The room is never the standalone Breakout page, so
    /// <c>breakout</c> is the account's current access (WPF <c>BreakoutAccess.Current(false)</c>) and the audio is the
    /// room's own three levels.</summary>
    internal static JObject RoomInitWire(AppSettings s, bool fullBreakout, string lang, IDictionary<string, string> lex,
        JToken? plans, string bubbleSkin, int[] racingTracks)
    {
        // B31: the member's Motion setting, Full read as Reduced while Gentle Visuals is on (never the Windows flag).
        var motion = ConditioningControlPanel.Services.Chaos.HostedPageMotion.ForPage(s.MotionLevel, s.GentleVisuals);
        return JObject.FromObject(new
        {
            type = "init",
            protocol = BackRoomBridge.Protocol,
            racingTracks,
            breakout = BreakoutEntitlementWire(fullBreakout),
            breakoutStandalone = false,
            sp = s.SkillPoints,
            reduced = motion != MotionLevel.Full,
            invertLook = s.BackRoomInvertLook,
            welcomeSeen = s.BackRoomWelcomeSeen,
            motion = motion.ToString().ToLowerInvariant(),
            intensity = BackRoomWire.IntensityWire(s, motion),
            lang,
            gates = BackRoomWire.GatesWire(s), media = BackRoomWire.MediaWire(s), audio = BackRoomWire.AudioWire(s),
            intensityChoice = BackRoomWire.IntensityChoiceWire(s),
            lex,
            stations = BackRoomApi.Ops.Keys.ToArray(),
            open = (bool?)null,
            // WPF :685: the counter + E opens the Prize Counter (open-prize-counter, contract 1), not the 2D cards.
            prizeCounter = true,
            // WPF :688: the plan list for the end cards (Breakout demo end, bank cash-out); a price shows only with it.
            plans,
            // WPF :690: the worn bubble skin for Breakout's bubbles (soap = today's bubble).
            bubbleSkin,
        });
    }

    /// <summary>WPF SettingsMessage (:700-714), field for field.</summary>
    internal static JObject RoomSettingsWire(string type, AppSettings s, bool fullBreakout, string bubbleSkin)
    {
        var motion = ConditioningControlPanel.Services.Chaos.HostedPageMotion.ForPage(s.MotionLevel, s.GentleVisuals);   // B31
        return JObject.FromObject(new
        {
            type, motion = motion.ToString().ToLowerInvariant(), intensity = BackRoomWire.IntensityWire(s, motion),
            breakout = BreakoutEntitlementWire(fullBreakout),
            breakoutStandalone = false,
            reduced = motion != MotionLevel.Full, gates = BackRoomWire.GatesWire(s), intensityChoice = BackRoomWire.IntensityChoiceWire(s),
            invertLook = s.BackRoomInvertLook,
            media = BackRoomWire.MediaWire(s), audio = BackRoomWire.AudioWire(s),
            bubbleSkin,
        });
    }

    /// <summary>WPF BreakoutAccess.Project (BreakoutAccess.cs:12): the full game (8 story walls, endless) or the demo.</summary>
    internal static object BreakoutEntitlementWire(bool fullAllowed) => fullAllowed
        ? new { storyLimit = 8, endless = true, demo = false }
        : new { storyLimit = 3, endless = false, demo = true };

    private static bool FullBreakoutAllowedSafe()
    {
        try { return FullBreakoutAllowed; }
        catch (Exception ex) { Log.Debug("BackRoom: breakout access: {E}", ex.Message); return false; }
    }

    /// <summary>WPF Lex (:37): each key once, in the current language.</summary>
    private static Dictionary<string, string> Lex(IEnumerable<string> keys) =>
        keys.Distinct(StringComparer.Ordinal).ToDictionary(k => k, Loc.Get, StringComparer.Ordinal);

    private static JToken? RoomPlans()
    {
        try { return ConditioningControlPanel.Services.Vault.PlanCatalog.ToWire(ConditioningControlPanel.Services.Vault.PlanCatalog.Current); }
        catch (Exception ex) { Log.Debug("BackRoom: plans: {E}", ex.Message); return null; }
    }

    private static string RoomBubbleSkin()
    {
        try { return ConditioningControlPanel.BubbleCore.BubbleSkinChoice.Current(); }
        catch (Exception ex) { Log.Debug("BackRoom: bubble skin: {E}", ex.Message); return "soap"; }
    }

    /// <summary>WPF :666 <c>RacingAccess.PurchasedTracks</c>: the room keeps reading real purchases.</summary>
    private static int[] RoomRacingTracks()
    {
        try { return ConditioningControlPanel.Services.Race.RacingAccess.PurchasedTracks; }
        catch (Exception ex) { Log.Debug("BackRoom: racing tracks: {E}", ex.Message); return Array.Empty<int>(); }
    }

    // WPF SetOption (:438-443): every validated room-option, media source and niche add / remove / toggle included,
    // goes through the one writer (WPF ApplyRoomOption, here BackRoomWire) and is saved.
    private void ApplyBackRoomOption(BackRoomBridge.RoomOption option)
    {
        if (!SameRoomAccount()) return;
        BackRoomWire.ApplyRoomOption(CoreSettings.Current, option);
        CoreSettings.Save();
    }

    private sealed class OfflineRoomRelay : IBackRoomRelay
    {
        public Task<BackRoomStationResult> RelayAsync(string station, string op, string? idem, JObject? body,
            System.Threading.CancellationToken ct = default) => Task.FromResult(BackRoomStationResult.Refuse("offline"));
    }
}
