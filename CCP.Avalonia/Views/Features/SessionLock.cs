using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.LogicalTree;

namespace ConditioningControlPanel.Avalonia.Views.Features
{
    /// <summary>
    /// PORTED from ConditioningControlPanel/Features/SessionLock.cs: the XAML marker for "this
    /// control sets a value a running session OWNS" (dosage; comfort stays unmarked). See the WPF
    /// class remarks for the classification rule. MainShellWindow.SessionFeatureLock.cs sweeps it.
    /// </summary>
    public sealed class SessionLock : AvaloniaObject
    {
        public static readonly AttachedProperty<bool> OwnedProperty =
            AvaloniaProperty.RegisterAttached<SessionLock, Control, bool>("Owned");

        // The reason sits ABOVE the control's own tip (animation priority) instead of replacing it, so a tip
        // bound to a loc key is still that binding when the lock lifts and follows a later language switch
        // (WPF SessionLock.cs:131, 149-150 captures the Binding and restores it with SetBinding).
        private static readonly AttachedProperty<IDisposable?> TipHoldProperty =
            AvaloniaProperty.RegisterAttached<SessionLock, Control, IDisposable?>("TipHold");

        private static readonly AttachedProperty<bool> ToolTipSavedProperty =
            AvaloniaProperty.RegisterAttached<SessionLock, Control, bool>("ToolTipSaved");

        public static void SetOwned(Control element, bool value) => element.SetValue(OwnedProperty, value);
        public static bool GetOwned(Control element) => element.GetValue(OwnedProperty);

        /// <summary>WPF ApplyLockToolTip: borrow the tooltip while locked, put the original back
        /// (binding included) on unlock. Idempotent both ways; unlocked with nothing saved is a no-op.</summary>
        internal static void ApplyLockToolTip(Control element, bool locked, string? reason)
        {
            if (locked)
            {
                if (!element.GetValue(ToolTipSavedProperty))
                {
                    // A row combo may wear RowComboFit's full-value tip: give the box its own tip back
                    // first, so the box's own tip is what gets saved (WPF 7.4 review, wave 8).
                    if (element is ComboBox fit) global::ConditioningControlPanel.Avalonia.Controls.Rows.RowComboFit.ReleaseTip(fit);
                    element.SetValue(ToolTipSavedProperty, true);
                }
                element.GetValue(TipHoldProperty)?.Dispose();
                element.SetValue(TipHoldProperty, element.SetValue(ToolTip.TipProperty, (object?)reason, BindingPriority.Animation));
                // WPF ToolTipService.SetShowOnDisabled(element, true): the sweep disables the control,
                // and the reason is only worth anything if the player can read it on the greyed row.
                ToolTip.SetShowOnDisabled(element, true);
            }
            else if (element.GetValue(ToolTipSavedProperty))
            {
                element.GetValue(TipHoldProperty)?.Dispose();
                element.ClearValue(TipHoldProperty);
                element.ClearValue(ToolTipSavedProperty);
                element.ClearValue(ToolTip.ShowOnDisabledProperty);
                // A row combo whose value is trimmed right now shows it whole again over its own tip.
                if (element is ComboBox fitted) global::ConditioningControlPanel.Avalonia.Controls.Rows.RowComboFit.Refresh(fitted);
            }
        }

        /// <summary>True while a lock has borrowed this element's tool tip (RowComboFit stands aside).</summary>
        internal static bool HoldsToolTip(AvaloniaObject element) => element.GetValue(ToolTipSavedProperty);

        /// <summary>Every marked control under <paramref name="root"/>, collapsed ones included
        /// (logical tree, so a hidden tab is still painted - WPF FindOwnedControls).</summary>
        internal static IEnumerable<Control> FindOwnedControls(Control root) =>
            root.GetLogicalDescendants().OfType<Control>().Where(GetOwned);
    }
}
