using System;
using System.ComponentModel;
using Avalonia.Threading;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Companion;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// Which look the 3D companion wears outside her dressing room (owner pick 2026-12-10, "local bake on close"). The room
/// saves her look record (<c>AppSettings.Avatar3dLook</c>) after every change while it is down; nobody outside the room
/// acts on those saves until the room has closed. Then, and whenever the saved look changes while the room is up (the
/// room's last frame after a scrim close, the account's copy from another PC), the look's name
/// (<see cref="Avatar3dLookHash"/>, null = her start look) is compared with the one last handed out, and a new one is
/// raised once through <see cref="Changed"/>, on the UI thread. The tube plays its reveal on it and the look bake
/// queues the look.
/// </summary>
internal static class Avatar3dLookWatch
{
    /// <summary>The saved record's text (a seam for tests).</summary>
    internal static Func<string?> SavedLook { get; set; } = () => CoreSettings.Current?.Avatar3dLook;

    /// <summary>Whether the dressing room is down (a seam for tests).</summary>
    internal static Func<bool> RoomOpen { get; set; } = () => Views.Games.DressingRoomHost.IsOpen;

    /// <summary>Raised once per new look outside the room: the look's name, null for her start look.</summary>
    internal static event Action<string?>? Changed;

    private static bool _started;
    private static AppSettings? _watched;
    private static string? _worn;

    /// <summary>The name of the look last handed out (null = her start look).</summary>
    internal static string? Worn => _worn;

    /// <summary>The look she wears now as saved (read fresh, not the last one handed out).</summary>
    internal static string? SavedHash => Avatar3dLookHash.Of(SavedLook());

    /// <summary>Starts watching (idempotent): the look saved now counts as handed out, so a start never reveals.</summary>
    internal static void Start()
    {
        if (_started) return;
        _started = true;
        _worn = SavedHash;
        Views.Games.DressingRoomHost.Closed -= OnRoomClosed;
        Views.Games.DressingRoomHost.Closed += OnRoomClosed;
        Watch(CoreSettings.Current);
    }

    private static void OnRoomClosed(string reason) => Check();

    private static void Watch(AppSettings? settings)
    {
        if (ReferenceEquals(settings, _watched)) return;
        if (_watched != null) _watched.PropertyChanged -= OnSettingChanged;
        _watched = settings;
        if (settings != null) settings.PropertyChanged += OnSettingChanged;
    }

    private static void OnSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AppSettings.Avatar3dLook)) return;
        if (Dispatcher.UIThread.CheckAccess()) Check();
        else Dispatcher.UIThread.Post(Check);
    }

    /// <summary>Compares the saved look with the one handed out and raises <see cref="Changed"/> when it moved and the
    /// room is up. UI thread.</summary>
    internal static void Check()
    {
        try
        {
            Watch(CoreSettings.Current);
            if (RoomOpen()) return;
            var now = SavedHash;
            if (now == _worn) return;
            _worn = now;
            Log.Information("Avatar3d: she wears another look outside the room ({Look})", now ?? "start look");
            Changed?.Invoke(now);
        }
        catch (Exception ex) { Log.Debug("Avatar3d: look watch: {E}", ex.Message); }
    }

    /// <summary>Tests: forget everything.</summary>
    internal static void ResetForTests()
    {
        if (_watched != null) _watched.PropertyChanged -= OnSettingChanged;
        _watched = null;
        Views.Games.DressingRoomHost.Closed -= OnRoomClosed;
        _started = false;
        _worn = null;
        Changed = null;
    }
}
