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
    static partial void RegisterBackRoom(Dictionary<string, Game> games) =>
        games[BackRoomId] = new(BackRoomId, "play_backroom_title", "backroom/index.html", BackRoomGate);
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
    private BackRoomBridge? _room;
    private AppSettings? _roomSettings;
    private SettingsService? _roomService;
    private string? _roomAccount;
    // WPF BackRoomHostService.cs:399-447. Reuse protocol validation, deadlines and close watchdog.
    private void OpenBackRoom()
    {
        _roomAccount = FriendsHead.Identity()?.UnifiedId;
        _room = new BackRoomBridge(new BackRoomBridge.Deps
        {
            // WPF BackRoomHostService.cs:424,750-755: inline on the UI thread, else marshalled.
            Post = message =>
            {
                if (Dispatcher.UIThread.CheckAccess()) { if (!_closing) Post(message); }
                else Dispatcher.UIThread.Post(() => { if (!_closing) Post(message); });
            },
            Relay = BackRoomRelay(sp => _room?.AdoptSp(sp, SameRoomAccount)),
            // WPF BackRoomHostService.cs:429 Fx = Fx: picture washes, GIF rain and station subliminals. WPF :431 also
            // passes Voice; this head has no recorded-clip room voice yet, so the bridge keeps its silent default.
            Fx = HubRoomEffects,
            Media = new BundledRoomMedia(() => _server!),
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
            SetSp = sp => { if (SameRoomAccount()) CoreSettings.Current.SkillPoints = sp; },
            SetOption = option => Dispatcher.UIThread.Post(() => ApplyBackRoomOption(option)),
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
    // WPF BackRoomHostService.cs:689-720: external balance and settings changes reach an open room.
    private void RoomSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        // WPF BackRoomHostService.cs:367-380 keeps the room open on an account change; writes stay pinned.
        if (!SameRoomAccount() || !IsReady) return;
        if (e.PropertyName == nameof(AppSettings.SkillPoints))
            _room?.OnSpChanged(CoreSettings.Current.SkillPoints, "settings");
        else if (e.PropertyName?.StartsWith("BackRoom", StringComparison.Ordinal) == true ||
                 e.PropertyName == nameof(AppSettings.MotionLevel))
            _room?.PushSettings(BackRoomSettings("settings"));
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
        try { Activate(); Web.Focus(); } catch (Exception ex) { Log.Debug("BackRoom: focus after the counter: {E}", ex.Message); }
    }

    /// <summary>WPF OnWindowActivated (:641): the counter window and the room are siblings, so a click on the held room
    /// raised it over the counter; the counter owns the room until it closes. Otherwise a late activation wakes a
    /// panic-held room.</summary>
    private void OnBackRoomActivated()
    {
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
        var result = JObject.FromObject(BackRoomSettings("init"));
        result["protocol"] = BackRoomBridge.Protocol;
        result["sp"] = CoreSettings.Current.SkillPoints;
        result["lang"] = CoreSettings.Current.Language;
        result["welcomeSeen"] = CoreSettings.Current.BackRoomWelcomeSeen;
        result["lex"] = JObject.FromObject(LocalizationManager.Instance.KeysWithPrefix("br_")
            .ToDictionary(k => k, Loc.Get));
        result["stations"] = JArray.FromObject(BackRoomApi.Ops.Keys);
        result["open"] = null;
        result["breakoutStandalone"] = false;
        // WPF BuildInit (:671): the counter + E opens the Prize Counter (open-prize-counter, contract 1) instead of the
        // 2D station cards.
        result["prizeCounter"] = true;
        return result;
    }
    private static object BackRoomSettings(string type)
    {
        var s = CoreSettings.Current;
        return new
        {
            type, reduced = s.MotionLevel != MotionLevel.Full,
            motion = s.MotionLevel.ToString().ToLowerInvariant(),
            intensity = s.MotionLevel == MotionLevel.Full ? s.BackRoomFxIntensity.ToString().ToLowerInvariant() : "calm",
            intensityChoice = s.BackRoomFxIntensity.ToString().ToLowerInvariant(),
            invertLook = s.BackRoomInvertLook,
            gates = new { flash = true, subliminal = true, spiral = true, brainDrain = true, tunnel = s.BackRoomTunnel, melt = s.BackRoomMelt },
            audio = new { sub = s.BackRoomSubVolume / 100.0, sfx = s.BackRoomSfxVolume / 100.0, music = s.BackRoomMusicVolume / 100.0 },
        };
    }

    // WPF BackRoomHostService.cs:60-87. Remaining media options belong with the real media feed.
    private void ApplyBackRoomOption(BackRoomBridge.RoomOption option)
    {
        if (!SameRoomAccount()) return;
        var s = CoreSettings.Current;
        switch (option.Key)
        {
            case BackRoomBridge.OptionTunnel: s.BackRoomTunnel = option.On; break;
            case BackRoomBridge.OptionMelt: s.BackRoomMelt = option.On; break;
            case BackRoomBridge.OptionInvertLook: s.BackRoomInvertLook = option.On; break;
            case BackRoomBridge.OptionWelcomeSeen: s.BackRoomWelcomeSeen = option.On; break;
            case BackRoomBridge.OptionIntensity when option.Intensity is { } i: s.BackRoomFxIntensity = i; break;
            case BackRoomBridge.OptionSubVolume when option.Level is { } sub: s.BackRoomSubVolume = sub; break;
            case BackRoomBridge.OptionSfxVolume when option.Level is { } sfx: s.BackRoomSfxVolume = sfx; break;
            case BackRoomBridge.OptionMusicVolume when option.Level is { } music: s.BackRoomMusicVolume = music; break;
            default: return;
        }
        CoreSettings.Save();
    }

    // WPF BackRoomMedia.cs:60-61,296-316: bundled fallback art, mapped through this head's asset server.
    private sealed class BundledRoomMedia(Func<WebAssetServer> server) : IBackRoomMedia
    {
        public BackRoomMediaDeal Deal(string station, int seed, int count = 4)
        {
            var deal = new NullBackRoomMedia(Loc.Get).Deal(station, seed, count);
            return deal with { Gifs = deal.Gifs.Select(g => g with
            {
                Url = server().Url(new Uri(g.Url).AbsolutePath.TrimStart('/')),
            }).ToArray() };
        }
    }

    private sealed class OfflineRoomRelay : IBackRoomRelay
    {
        public Task<BackRoomStationResult> RelayAsync(string station, string op, string? idem, JObject? body,
            System.Threading.CancellationToken ct = default) => Task.FromResult(BackRoomStationResult.Refuse("offline"));
    }
}
