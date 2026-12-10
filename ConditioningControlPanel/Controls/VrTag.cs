using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ConditioningControlPanel.Localization;

namespace ConditioningControlPanel.Controls
{
    /// <summary>
    /// The small "VR" tag on every in-app list row of a catalogue video that has VR (owner 2026-12-10:
    /// "add also a VR support tag on the catalogue entries and wherever we show the video in app in a
    /// list"). One control, so the catalogue picker, the Deeper library, the companion's video links and
    /// the VR page wear the same mark. Code-only and frozen brushes: it sits in list templates that are
    /// rebuilt often. Whether a row has VR is <see cref="Services.Vr.VrIndexService.HasVr"/>.
    /// </summary>
    public sealed class VrTag : Border
    {
        private static readonly Brush Fill = Frozen(Color.FromArgb(0x33, 0x5F, 0xE3, 0xFF));
        private static readonly Brush Rim = Frozen(Color.FromRgb(0x5F, 0xE3, 0xFF));
        private static readonly Brush Ink = Frozen(Color.FromRgb(0xC8, 0xF6, 0xFF));

        private static Brush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        public VrTag()
        {
            Background = Fill;
            BorderBrush = Rim;
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(6);
            Padding = new Thickness(5, 0, 5, 1);
            Margin = new Thickness(6, 0, 0, 0);
            VerticalAlignment = VerticalAlignment.Center;
            SnapsToDevicePixels = true;
            var text = new TextBlock
            {
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = Ink,
                VerticalAlignment = VerticalAlignment.Center,
            };
            text.SetBinding(TextBlock.TextProperty,
                new System.Windows.Data.Binding("[vr_tag]") { Source = LocalizationManager.Instance });
            Child = text;
            SetBinding(ToolTipProperty,
                new System.Windows.Data.Binding("[vr_tag_tooltip]") { Source = LocalizationManager.Instance });
        }

        /// <summary>A tag that shows only when <paramref name="hasVr"/>; collapsed otherwise.</summary>
        public static VrTag For(bool hasVr) => new() { Visibility = hasVr ? Visibility.Visible : Visibility.Collapsed };
    }
}
