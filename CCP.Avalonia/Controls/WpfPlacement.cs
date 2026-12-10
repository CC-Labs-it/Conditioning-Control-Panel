using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;

namespace ConditioningControlPanel.Avalonia.Controls;

/// <summary>
/// WPF <c>Popup.Placement</c> Bottom / Top / Left / Right on an Avalonia popup, context menu or tooltip.
///
/// <para>The same names place differently on the two heads. WPF hangs the popup from the target's corner: Bottom puts
/// the popup's top-left on the target's bottom-left, Top its bottom-left on the target's top-left, Right its top-left on
/// the target's top-right, Left its top-right on the target's top-left (dotnet/wpf Popup.GetPointCombination), and
/// HorizontalOffset / VerticalOffset move it from there. Avalonia's Bottom / Top CENTRE the popup across the target and
/// its Left / Right centre it down the target's side, so a WPF Bottom popup drawn with Avalonia's Bottom sat half its
/// extra width further left (desk run 1210, the radio list). Avalonia's edge-aligned modes are WPF's corners.</para>
///
/// <para>At a screen edge WPF tries the primary corner and the mirrored one on the main axis (Bottom/Top swap above
/// and below, Left/Right swap sides) and slides the popup back on screen, never shrinking it; Avalonia's default
/// adjustment also flips across and resizes. <see cref="Adjust"/> is WPF's set: slide both ways, flip on the main
/// axis only.</para>
///
/// <para>Code: <c>WpfPlacement.Apply(popup, WpfPlacementMode.Bottom)</c>; XAML: <c>fx:WpfPlacement.Mode="Bottom"</c>
/// on a Popup, ContextMenu or flyout (the port of a WPF ContextMenu opened from a button) instead of
/// <c>Placement="Bottom"</c>. Tooltips take only the mode (Avalonia's ToolTip has no adjustment property). Pointer /
/// Mouse / Custom placements are equal on both heads and do not come here.</para>
/// </summary>
public sealed class WpfPlacement
{
    private WpfPlacement() { }

    public static readonly AttachedProperty<WpfPlacementMode> ModeProperty =
        AvaloniaProperty.RegisterAttached<AvaloniaObject, WpfPlacementMode>("Mode", typeof(WpfPlacement));

    public static WpfPlacementMode GetMode(AvaloniaObject o) => o.GetValue(ModeProperty);
    public static void SetMode(AvaloniaObject o, WpfPlacementMode v) => o.SetValue(ModeProperty, v);

    static WpfPlacement()
    {
        ModeProperty.Changed.AddClassHandler<Popup>((p, e) => { if (e.NewValue is WpfPlacementMode m && m != WpfPlacementMode.None) Apply(p, m); });
        ModeProperty.Changed.AddClassHandler<ContextMenu>((c, e) => { if (e.NewValue is WpfPlacementMode m && m != WpfPlacementMode.None) Apply(c, m); });
        ModeProperty.Changed.AddClassHandler<PopupFlyoutBase>((f, e) => { if (e.NewValue is WpfPlacementMode m && m != WpfPlacementMode.None) Apply(f, m); });
    }

    /// <summary>The Avalonia mode that hangs the popup from the same corner as WPF's <paramref name="m"/>.</summary>
    public static PlacementMode ModeFor(WpfPlacementMode m) => m switch
    {
        WpfPlacementMode.Bottom => PlacementMode.BottomEdgeAlignedLeft,
        WpfPlacementMode.Top => PlacementMode.TopEdgeAlignedLeft,
        WpfPlacementMode.Right => PlacementMode.RightEdgeAlignedTop,
        WpfPlacementMode.Left => PlacementMode.LeftEdgeAlignedTop,
        _ => throw new System.ArgumentOutOfRangeException(nameof(m), m, "a WPF corner placement"),
    };

    /// <summary>WPF's screen-edge behaviour for <paramref name="m"/>: slide on screen both ways, flip on the main axis.</summary>
    public static PopupPositionerConstraintAdjustment Adjust(WpfPlacementMode m) =>
        PopupPositionerConstraintAdjustment.SlideX | PopupPositionerConstraintAdjustment.SlideY
        | (m is WpfPlacementMode.Left or WpfPlacementMode.Right ? PopupPositionerConstraintAdjustment.FlipX : PopupPositionerConstraintAdjustment.FlipY);

    public static T Apply<T>(T popup, WpfPlacementMode m) where T : Popup
    {
        popup.Placement = ModeFor(m);
        popup.PlacementConstraintAdjustment = Adjust(m);
        return popup;
    }

    public static ContextMenu Apply(ContextMenu menu, WpfPlacementMode m)
    {
        menu.Placement = ModeFor(m);
        menu.PlacementConstraintAdjustment = Adjust(m);
        return menu;
    }

    public static PopupFlyoutBase Apply(PopupFlyoutBase flyout, WpfPlacementMode m)
    {
        flyout.Placement = ModeFor(m);
        flyout.PlacementConstraintAdjustment = Adjust(m);
        return flyout;
    }

    /// <summary>A tooltip placed against its owner as WPF's ToolTipService.Placement <paramref name="m"/>.</summary>
    public static void ApplyToolTip(Control owner, WpfPlacementMode m) => ToolTip.SetPlacement(owner, ModeFor(m));
}

/// <summary>WPF PlacementMode names that place differently on Avalonia (see <see cref="WpfPlacement"/>).</summary>
public enum WpfPlacementMode { None, Bottom, Top, Left, Right }
