using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace ConditioningControlPanel.Services
{
    // ModCreatorDraftGate moved to CCP.Core/Services/ModCreatorDraftGate.cs.
    /// <summary>Which routed events in the Mod Creator form are real value changes. A ComboBox opening its dropdown
    /// (its inner ToggleButton), an Expander header, a scrollbar track (RepeatButton), a list row selection and an audio
    /// preview button are not.</summary>
    internal static class ModCreatorEditSignal
    {
        private static readonly ConditionalWeakTable<Button, object> Passive = new();

        /// <summary>A button that never changes the mod (preview, export a list).</summary>
        public static void MarkPassive(Button button) => Passive.AddOrUpdate(button, Passive);

        public static bool IsEdit(RoutedEvent evt, object? source, int changedItems = 1)
        {
            if (evt == TextBoxBase.TextChangedEvent) return source is TextBox { IsReadOnly: false };
            if (evt == ToggleButton.CheckedEvent || evt == ToggleButton.UncheckedEvent) return source is CheckBox or RadioButton;
            if (evt == Selector.SelectionChangedEvent) return source is ComboBox && changedItems > 0;
            if (evt == ButtonBase.ClickEvent) return source is Button b && !IsPassive(b);
            return false;
        }

        private static bool IsPassive(Button b) =>
            Passive.TryGetValue(b, out _) || b.Content is string s && (s == "▶" || s == "⏹");
    }
}
