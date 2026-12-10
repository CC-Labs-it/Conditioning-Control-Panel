using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;

namespace ConditioningControlPanel.Avalonia.Controls
{
    /// <summary>
    /// How a text box placeholder is drawn. WPF never uses a templated placeholder: every hint is an
    /// opaque TextBlock (or text in the box itself) in a brush its page names, the same whether the
    /// box is hovered, focused or idle (LeaderboardTabView.xaml:811, DeeperTabView.xaml:679-682,
    /// PresetsTabView.xaml:933-936, Resources/Theme/MainWindow.xaml:1725-1731, ModCreatorWindow.xaml.cs:488).
    /// Fluent's TextBox template draws <c>PART_Placeholder</c> at Opacity 0.5, set on the part itself
    /// (Template priority, which no plain style outranks), and swaps its colour on hover and focus.
    /// Installed once for every TextBox: the part is drawn at full strength in the box's own
    /// <see cref="TextBox.PlaceholderForeground"/> in every state, so a box names WPF's brush there
    /// and nothing else. Both are local values on the template part, the only rung above the
    /// template's own setters and Fluent's state styles.
    /// <para><see cref="HideWhileFocusedProperty"/> is for WPF's fake watermark (text in the box that
    /// clears on focus, ModCreatorWindow.xaml.cs:484-512). TextBox itself writes the part's IsVisible
    /// as a local value, so the hint is taken out by its opacity instead.</para>
    /// </summary>
    public static class PlaceholderLook
    {
        public static readonly AttachedProperty<bool> HideWhileFocusedProperty =
            AvaloniaProperty.RegisterAttached<TextBox, bool>("HideWhileFocused", typeof(PlaceholderLook));

        public static bool GetHideWhileFocused(TextBox box) => box.GetValue(HideWhileFocusedProperty);
        public static void SetHideWhileFocused(TextBox box, bool value) => box.SetValue(HideWhileFocusedProperty, value);

        private static bool _installed;
        private static readonly ConditionalWeakTable<TextBox, TextBlock> Parts = new();

        internal static void Install()
        {
            if (_installed) return;
            _installed = true;
            TemplatedControl.TemplateAppliedEvent.AddClassHandler<TextBox>((box, e) => Apply(box, e));
            InputElement.IsFocusedProperty.Changed.AddClassHandler<TextBox>((box, _) => Strength(box));
            HideWhileFocusedProperty.Changed.AddClassHandler<TextBox>((box, _) => Strength(box));
        }

        private static void Apply(TextBox box, TemplateAppliedEventArgs e)
        {
            if (e.NameScope.Find<TextBlock>("PART_Placeholder") is not { } part) { Parts.Remove(box); return; }
            Parts.AddOrUpdate(box, part);
            part.Bind(TextBlock.ForegroundProperty, box.GetObservable(TextBox.PlaceholderForegroundProperty));
            Strength(box);
        }

        private static void Strength(TextBox box)
        {
            if (Parts.TryGetValue(box, out var part))
                part.Opacity = GetHideWhileFocused(box) && box.IsFocused ? 0 : 1;
        }
    }
}
