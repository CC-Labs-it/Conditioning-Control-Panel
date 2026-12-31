// The look bake on the tube (owner pick 2026-12-10, "local bake on close"): she plays her clips for the look she left
// the dressing room in once they are baked on this PC (Platform/Avatar3dLookBaker). The switch happens inside the look
// reveal (AvatarTubeWindow.LookReveal.cs): when she leaves the room in a look already baked, at once; otherwise when the
// bake lands, with the reveal played again for it. While a bake runs, a thin ring fills round the hanger coin, quietly
// (no motion of its own beyond the fill, an IN and an OUT fade), and it goes when the bake lands or stands down.

using System;
using System.Threading.Tasks;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;

using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.Companion;
using ConditioningControlPanel.Services.Safety;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.AvatarTube;

public partial class AvatarTubeWindow
{
    private bool _lookBakeWatching;

    /// <summary>Plays her clips again from the look she now wears (a seam: tests count the calls).</summary>
    internal Action? LookReplay { get; set; }

    /// <summary>
    /// The swap for <paramref name="look"/>: her baked clips when that look's pack is finished, the shipped clips when
    /// she goes back to her start look, else null (no bake yet: she keeps the clips she plays, and the bake's landing
    /// plays the reveal again with the swap).
    /// </summary>
    internal Action? BakedLookSwap(string? look)
    {
        var select = SelectBakedLook(look);
        return select == null ? null : () => { select(); ReplayHer(); };
    }

    // #1948. Classic ignores a finished bake. Pick it up when her 3D set returns, before the normal
    // idle load, without playing a second clip or exposing the dressing room's work in progress.
    private void PrepareSavedLook(bool gateOn, string? folder, string generation)
    {
        if (!_lookBakeWatching || !DressingRoom.DoorOpen(gateOn, folder, generation, filesInstalled: true)
            || Avatar3dLookWatch.RoomOpen()) return;
        SelectBakedLook(Avatar3dLookWatch.SavedHash)?.Invoke();
    }

    private static Action? SelectBakedLook(string? look)
    {
        if (look == null)
            return Avatar3dShipped.Look == null ? null : () => Avatar3dShipped.WearLook(null, null);
        if (Avatar3dShipped.Look?.Hash == look) return null;
        if (Avatar3dLookBaker.CompletePack(look) is not { } pack) return null;
        return () =>
        {
            Avatar3dShipped.WearLook(look, pack);
            try { Avatar3dLookBaker.Cache.Touch(look); } catch (Exception ex) { Log.Debug("Avatar tube: look stamp: {E}", ex.Message); }
        };
    }

    /// <summary>The latest replay: done once her clip of the new look is up (the dressing smoke clears then).</summary>
    internal Task LookReplaySettled { get; private set; } = Task.CompletedTask;

    /// <summary>She starts an idle clip from the look she wears now (the next clip load reads the new pack).</summary>
    private void ReplayHer()
    {
        LookReplaySettled = Task.CompletedTask;
        if (LookReplay is { } replay) { replay(); return; }
        if (_rainMap != null && !_avatarSetsClosed && IsVisible) LookReplaySettled = PlayRainClip(PickRainIdle());
    }

    private void WatchLookBake()
    {
        if (_lookBakeWatching) return;
        _lookBakeWatching = true;
        Avatar3dLookBaker.Landed += OnHerLookBaked;
        Avatar3dLookBaker.ProgressChanged += OnLookBakeProgress;
        try { Avatar3dLookBaker.Start(); }
        catch (Exception ex) { Log.Warning("Avatar tube: the look bake did not start ({Error})", ex.Message); }
    }

    private void ReleaseLookBake()
    {
        if (!_lookBakeWatching) return;
        _lookBakeWatching = false;
        Avatar3dLookBaker.Landed -= OnHerLookBaked;
        Avatar3dLookBaker.ProgressChanged -= OnLookBakeProgress;
    }

    /// <summary>A look's clips are in: when it is the look she wears, the reveal plays again with the swap.</summary>
    internal void OnHerLookBaked(string look)
    {
        if (_avatarSetsClosed || look != Avatar3dLookWatch.SavedHash || !HerSetOnTube()) return;
        if ((LookSwapFor ?? BakedLookSwap)(look) is { } swap) PlayLookReveal(swap);
    }

    /// <summary>The ring round the hanger: shown while a bake runs, its arc the share done.</summary>
    internal void OnLookBakeProgress(string? look, double done)
    {
        if (this.FindControl<Arc>("HangerBakeRing") is not { } ring) return;
        bool show = look != null;
        if (ring.Transitions == null)
            ring.Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(GentleVisuals.FadeMs(400)) } };
        ring.SweepAngle = Math.Clamp(done, 0, 1) * 359.9;
        ring.Opacity = show ? 0.85 : 0;
    }
}
