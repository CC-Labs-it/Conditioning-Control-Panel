using System;
using Avalonia.Controls;
using Avalonia.Input;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Companion;
using ConditioningControlPanel.Services.Safety;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.AvatarTube;

/// <summary>
/// The dressing room's door on the tube (owner 2026-12-08, step one): a hanger coin at the end of the title plate.
/// It shows only when <see cref="DressingRoom.DoorOpen"/> holds (the 3D switch on, the active mod's V2 slot holding the
/// 3D companion, the pill on 3D, her files installed) and the tube is not in portrait mode; otherwise it is gone and
/// nothing loads. A press opens the room in the panel's sheet, a second press closes it; the door going away while the
/// room is down closes the room.
/// </summary>
public partial class AvatarTubeWindow
{
    /// <summary>Whether her files are installed (a seam: tests set it): the shipped encrypted pack's room, or a private
    /// build's folder named by <see cref="DressingRoom.FilesVariable"/>.</summary>
    internal Func<bool> DressingFilesInstalled { get; set; } = static () => DressingRoom.FilesFolder() != null || Helpers.Avatar3dShipped.HasRoom;

    /// <summary>What a press does (a seam: tests count presses instead of opening a sheet).</summary>
    internal Func<bool> DressingRoomToggle { get; set; } = DressingRoomHost.Toggle;

    /// <summary>The hanger came or went (a seam: tests leave the room's warm-up alone). The host warms the room behind
    /// the scenes while the hanger shows and the app is idle, and lets a room nobody opens go (DressingRoomHost.DoorShown).</summary>
    internal Action<bool> DressingDoorChanged { get; set; } = DressingRoomHost.DoorShown;

    /// <summary>True while the hanger shows.</summary>
    internal bool DressingDoorShown => this.FindControl<Border>("BtnDressingRoom")?.IsVisible == true;

    private void UpdateDressingRoomDoor()
    {
        try
        {
            if (this.FindControl<Border>("BtnDressingRoom") is not { } hanger) return;
            bool gateOn = RainGateOn();
            bool open = !IsPortraitMode && DressingRoom.DoorOpen(gateOn, gateOn ? V2FolderFor(CoreMods.ActiveModId) : null,
                                                                 CoreSettings.Current?.AvatarGeneration, DressingFilesInstalled());
            if (hanger.IsVisible == open) return;
            hanger.IsVisible = open;
            DressingDoorChanged(open);
            if (open) { ToolTip.SetTip(hanger, Loc.Get("tube_dressing_room_tip")); SayWhereTheRoomIsOnce(); }
            else if (DressingRoomHost.IsOpen) DressingRoomHost.CloseFor(DressingRoomHost.CloseDoorGone);
            RequestInputShape();
        }
        catch (Exception ex) { Log.Debug("Avatar tube: dressing room door update failed ({Error})", ex.Message); }
    }

    // ----- preview bug 48: the hanger was hard to find for anyone not told. The room is also in her right-click menu
    // (MenuItemDressingRoom, shown while the hanger shows), and the first time the hanger shows she says where it is,
    // once per install, in her bubble with its own rules (hidden or muted tube, a game, an AI line up), text only.

    /// <summary>Where her "the hanger opens my room" line goes (a seam: tests catch it; null = her bubble).</summary>
    internal Action<string>? DressingHintSink { get; set; }

    private void SayWhereTheRoomIsOnce()
    {
        var s = CoreSettings.Current;
        if (s == null || s.Avatar3dDoorHintSeen || PanicAftermath.TriggersSilenced()) return;
        s.Avatar3dDoorHintSeen = true;
        try { CoreSettings.Save(); } catch (Exception ex) { Log.Debug("Avatar tube: hint flag save failed ({Error})", ex.Message); }
        var line = Loc.Get("tube_dressing_room_hint");
        if (DressingHintSink is { } sink) sink(line); else Giggle(line);
    }

    /// <summary>The right-click menu's Dressing room: the hanger's own press.</summary>
    private void OnMenuDressingRoom()
    {
        if (_avatarSetsClosed || !DressingDoorShown) return;
        if (!DressingRoomToggle()) Log.Information("Avatar tube: the dressing room could not open from the menu (no panel)");
    }

    private void OnDressingRoomPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        if (_avatarSetsClosed || !DressingDoorShown) return;
        if (!DressingRoomToggle()) Log.Information("Avatar tube: the dressing room could not open (no panel)");
    }
}
