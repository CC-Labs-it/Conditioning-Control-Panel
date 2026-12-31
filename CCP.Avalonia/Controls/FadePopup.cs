using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;

namespace ConditioningControlPanel.Avalonia.Controls;

/// <summary>
/// A <see cref="Popup"/> that fades OUT as WPF's PopupAnimation Fade does: when its owner (or light dismiss, or an
/// owner window deactivating) sets <c>IsOpen</c> false, the popup stays up while its child's opacity runs 1 to 0 over
/// WPF's 150 ms (<see cref="PopupOpenFx.DurationMs"/>, Popup.AnimationDelayTime), then closes. The open half is
/// <see cref="PopupOpenFx"/>'s Fade, which this popup also wears (<c>fx:PopupOpenFx.Animation="Fade"</c>).
/// <para>Avalonia's Popup closes inside its own IsOpen change handler, so the hold is a coercion of IsOpen: the
/// effective value stays true for the fade, then is released. Nothing is left half-faded:</para>
/// <list type="bullet">
/// <item>Motion Off (or a popup without the Fade motion): no hold, it closes at once as before.</item>
/// <item>A second open during the fade-out takes the fade back up from where it stands (WPF cancels its pending
/// destroy and reuses the window); if the owner moved the popup to another target meanwhile, it closes and reopens there.</item>
/// <item>The host going away (window closed, popup detached) ends the hold at once and rests the child.</item>
/// <item>A panic settles every running fade at once (<see cref="SettleAll"/>, PanicSurfaces "popup-fades").</item>
/// </list>
/// Owners that ask "is it up?" before reopening use <see cref="IsUp"/>, so a popup on its way out counts as closed,
/// as WPF's IsOpen already reads false then.
/// </summary>
public class FadePopup : Popup
{
    protected override Type StyleKeyOverride => typeof(Popup);

    private static readonly HashSet<FadePopup> Fading = new();
    private bool _shown, _releasing;
    private object? _hold;
    private object? _holdTarget;
    private Control? _hitChild;
    private bool _hitWas;

    static FadePopup()
    {
        IsOpenProperty.OverrideMetadata<FadePopup>(new StyledPropertyMetadata<bool>(
            coerce: (o, v) => o is FadePopup p ? p.CoerceIsOpen(v) : v));
    }

    public FadePopup()
    {
        Opened += (_, _) => _shown = true;
        Closed += (_, _) => { _shown = false; Finish(); };
    }

    /// <summary>True while the close is held for the fade-out.</summary>
    public bool IsClosing => _hold != null;

    /// <summary>Open and not on its way out: what WPF's IsOpen reads during its close fade.</summary>
    internal static bool IsUp(Popup? popup) => popup is { IsOpen: true } && popup is not FadePopup { IsClosing: true };

    /// <summary>Panic: every popup fading out closes now.</summary>
    internal static void SettleAll()
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(SettleAll); return; }
        foreach (var popup in Fading.ToArray()) popup.Finish();
    }

    private bool CoerceIsOpen(bool value)
    {
        if (_releasing) return value;
        if (value)
        {
            if (_hold != null) Reopen();
            return true;
        }
        if (_hold != null) return true;
        if (!_shown || !IsOpen || Child is not Control child
            || PopupOpenFx.GetAnimation(this) != PopupOpenFx.Motion.Fade || !PopupOpenFx.Allowed())
            return false;
        _holdTarget = PlacementTarget;
        // WPF HideWindow: SetHitTestable(false) for the fade, so the card takes no clicks on its way out.
        _hitChild = child;
        _hitWas = child.IsHitTestVisible;
        child.IsHitTestVisible = false;
        _hold = PopupOpenFx.FadeOut(child, run => { if (ReferenceEquals(run, _hold)) Finish(); });
        Fading.Add(this);
        return true;
    }

    private void Reopen()
    {
        bool moved = !ReferenceEquals(_holdTarget, PlacementTarget);
        EndHold();
        if (Child is not Control child) return;
        if (!moved)
        {
            PopupOpenFx.FadeIn(child);
            return;
        }
        // The owner closed it and opened it again at another anchor in one go: WPF repositions its window there.
        PopupOpenFx.Rest(child);
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsOpen || _hold != null) return;
            _releasing = true;
            try { Close(); }
            finally { _releasing = false; }
            SetCurrentValue(IsOpenProperty, true);
        });
    }

    /// <summary>Ends the hold: the popup closes (its IsOpen falls to the owner's value) and the child rests.</summary>
    private void Finish()
    {
        if (_hold == null) return;
        EndHold();
        _releasing = true;
        try { CoerceValue(IsOpenProperty); }
        finally { _releasing = false; }
        if (Child is Control child) PopupOpenFx.Rest(child);
    }

    private void EndHold()
    {
        _hold = null;
        _holdTarget = null;
        if (_hitChild != null) _hitChild.IsHitTestVisible = _hitWas;
        _hitChild = null;
        Fading.Remove(this);
    }
}
