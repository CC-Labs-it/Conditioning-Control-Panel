using System;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;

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
    /// <para><see cref="LeftProperty"/> is for a WPF hint that is an overlay at its own x rather than where
    /// the typed text starts (DeeperTabView.xaml:682 Margin 12, PresetsTabView.xaml:936 Margin 10). Fluent's
    /// part lives inside the clipping scroll viewer at the text's x, so moving it would cut it. The box then
    /// draws the hint as WPF does, a TextBlock laid over the whole box at that x and clipped to the box like
    /// WPF's grid, on the line the part sits on; the part stays the source of text, visibility and font
    /// style. Typed text and caret do not move.</para>
    /// </summary>
    public static class PlaceholderLook
    {
        public static readonly AttachedProperty<bool> HideWhileFocusedProperty =
            AvaloniaProperty.RegisterAttached<TextBox, bool>("HideWhileFocused", typeof(PlaceholderLook));

        /// <summary>The hint's x from the box's left edge, as WPF's twin draws it; NaN leaves the part where it is.</summary>
        public static readonly AttachedProperty<double> LeftProperty =
            AvaloniaProperty.RegisterAttached<TextBox, double>("Left", typeof(PlaceholderLook), double.NaN);

        public static bool GetHideWhileFocused(TextBox box) => box.GetValue(HideWhileFocusedProperty);
        public static void SetHideWhileFocused(TextBox box, bool value) => box.SetValue(HideWhileFocusedProperty, value);
        public static double GetLeft(TextBox box) => box.GetValue(LeftProperty);
        public static void SetLeft(TextBox box, double value) => box.SetValue(LeftProperty, value);

        private sealed class State
        {
            public TextBlock Part = null!;
            public Panel? Host;
            public Panel? Layer;
            public TextBlock? Hint;
            public bool Hooked;
            public IDisposable[] Bindings = Array.Empty<IDisposable>();
        }

        private static bool _installed;
        private static readonly ConditionalWeakTable<TextBox, State> States = new();

        internal static void Install()
        {
            if (_installed) return;
            _installed = true;
            TemplatedControl.TemplateAppliedEvent.AddClassHandler<TextBox>((box, e) => Apply(box, e));
            InputElement.IsFocusedProperty.Changed.AddClassHandler<TextBox>((box, _) => Strength(box));
            HideWhileFocusedProperty.Changed.AddClassHandler<TextBox>((box, _) => Strength(box));
            LeftProperty.Changed.AddClassHandler<TextBox>((box, _) => { if (States.TryGetValue(box, out var s)) Overlay(box, s); });
        }

        /// <summary>The TextBlock that draws this box's hint (the overlay when <see cref="LeftProperty"/> is set).</summary>
        internal static TextBlock? DrawnHint(TextBox box) =>
            States.TryGetValue(box, out var s) ? s.Hint ?? s.Part : null;

        private static void Apply(TextBox box, TemplateAppliedEventArgs e)
        {
            if (States.TryGetValue(box, out var old)) Drop(old);
            States.Remove(box);
            if (e.NameScope.Find<TextBlock>("PART_Placeholder") is not { } part) return;
            var state = new State { Part = part, Host = e.NameScope.Find<Border>("PART_BorderElement")?.GetVisualParent() as Panel };
            States.Add(box, state);
            part.Bind(TextBlock.ForegroundProperty, box.GetObservable(TextBox.PlaceholderForegroundProperty));
            Overlay(box, state);
        }

        private static void Overlay(TextBox box, State s)
        {
            if (double.IsNaN(GetLeft(box)) || s.Host is null)
            {
                Drop(s);
                Strength(box);
                return;
            }
            if (s.Hint is null)
            {
                var hint = new TextBlock { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
                s.Bindings = new[]
                {
                    hint.Bind(TextBlock.TextProperty, s.Part.GetObservable(TextBlock.TextProperty)),
                    hint.Bind(TextBlock.FontStyleProperty, s.Part.GetObservable(TextBlock.FontStyleProperty)),
                    hint.Bind(Visual.IsVisibleProperty, s.Part.GetObservable(Visual.IsVisibleProperty)),
                    hint.Bind(TextBlock.ForegroundProperty, box.GetObservable(TextBox.PlaceholderForegroundProperty)),
                };
                s.Hint = hint;
                s.Layer = new Panel { ClipToBounds = true, IsHitTestVisible = false, Children = { hint } };
                s.Host.Children.Add(s.Layer);
                if (!s.Hooked)
                {
                    s.Hooked = true;
                    s.Part.LayoutUpdated += (_, _) => Place(box, s);
                }
            }
            Place(box, s);
            Strength(box);
        }

        private static void Place(TextBox box, State s)
        {
            if (s.Hint is null || s.Layer is null || s.Host is null) return;
            // The part's y inside the host: the line the typed text sits on (Bounds carry no render transform).
            double y = 0;
            for (Visual? v = s.Part; v != null && v != s.Host; v = v.GetVisualParent()) y += v.Bounds.Y;
            var margin = new Thickness(GetLeft(box), y, 0, 0);
            if (s.Hint.Margin != margin) s.Hint.Margin = margin;
        }

        private static void Drop(State s)
        {
            foreach (var b in s.Bindings) b.Dispose();
            s.Bindings = Array.Empty<IDisposable>();
            if (s.Layer != null) s.Host?.Children.Remove(s.Layer);
            s.Layer = null;
            s.Hint = null;
        }

        private static void Strength(TextBox box)
        {
            if (!States.TryGetValue(box, out var s)) return;
            var shown = GetHideWhileFocused(box) && box.IsFocused ? 0 : 1;
            s.Part.Opacity = s.Hint is null ? shown : 0;
            if (s.Hint != null) s.Hint.Opacity = shown;
        }
    }
}
