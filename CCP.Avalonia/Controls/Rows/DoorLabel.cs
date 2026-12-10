using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ConditioningControlPanel.Emblems;

namespace ConditioningControlPanel.Avalonia.Controls.Rows
{
    /// <summary>
    /// Readable Rows reach (owner 2026-11-25, 7.4.1 round), the Avalonia twin of WPF
    /// <c>Controls/Rows/DoorLabel.cs</c>: the caption of an entry in a DOOR LIST, a side list whose
    /// entries open a page (the Studio rack, the Settings mini-rail), in the row label look: 16 Bold
    /// Nunito in 70% TextLight + 30% hue, like <see cref="RowLabel"/>. No emblem: the door keeps its
    /// own chip or icon beside it.
    ///
    /// <para>A TextBlock on purpose, so code that holds an entry's caption as a TextBlock (the rack
    /// sets Text and Opacity on it) keeps working, and so a door's on/off dimming stays Opacity.</para>
    ///
    /// <para>The hue: <see cref="HueKey"/> names a brush resource (the entry's own section hue, read
    /// as a live resource so a mod's theme recolours it), else the inherited <see cref="RowHue"/>,
    /// else PinkBrush. The colour is set locally, so a style that sets the host's Foreground (hover,
    /// checked) leaves it alone. It wraps rather than trims; a door list that can wrap must let its
    /// rows grow. No hyphenation (WPF broke long words mid-word without a hyphen).</para>
    /// </summary>
    public class DoorLabel : TextBlock
    {
        /// <summary>Resource key of the brush whose colour tints this label; null = inherited RowHue, then PinkBrush.</summary>
        public static readonly StyledProperty<string?> HueKeyProperty =
            AvaloniaProperty.Register<DoorLabel, string?>(nameof(HueKey));

        // The three brushes the tint reads, held as live resource bindings (WPF SetResourceReference).
        private static readonly StyledProperty<IBrush?> HueBrushProperty =
            AvaloniaProperty.Register<DoorLabel, IBrush?>("HueBrush");
        private static readonly StyledProperty<IBrush?> FallbackBrushProperty =
            AvaloniaProperty.Register<DoorLabel, IBrush?>("FallbackBrush");
        private static readonly StyledProperty<IBrush?> TextLightBrushProperty =
            AvaloniaProperty.Register<DoorLabel, IBrush?>("TextLightBrush");

        private IDisposable? _hueBinding;

        protected override Type StyleKeyOverride => typeof(TextBlock);

        public DoorLabel()
        {
            FontFamily = RowFonts.Nunito;
            FontSize = RowFonts.DoorSize;
            FontWeight = FontWeight.Bold;
            TextWrapping = TextWrapping.Wrap;
            TextTrimming = TextTrimming.None;
            VerticalAlignment = VerticalAlignment.Center;
            Bind(FallbackBrushProperty, this.GetResourceObservable("PinkBrush"));
            Bind(TextLightBrushProperty, this.GetResourceObservable("TextLightBrush"));
            Repaint();
        }

        public string? HueKey { get => GetValue(HueKeyProperty); set => SetValue(HueKeyProperty, value); }

        /// <summary>The colour this label is tinted with right now (own key, inherited, PinkBrush).</summary>
        public Color EffectiveHue =>
            GetValue(HueBrushProperty) is ISolidColorBrush own && own.Color.A != 0
                ? own.Color
                : RowHue.Resolve(this, Colors.Transparent, GetValue(FallbackBrushProperty) ?? RowHue.FindBrush(this, "PinkBrush"));

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == HueKeyProperty)
            {
                _hueBinding?.Dispose();
                _hueBinding = null;
                var key = change.GetNewValue<string?>();
                if (string.IsNullOrEmpty(key)) ClearValue(HueBrushProperty);
                else _hueBinding = Bind(HueBrushProperty, this.GetResourceObservable(key));
                Repaint();
            }
            else if (change.Property == HueBrushProperty || change.Property == FallbackBrushProperty
                     || change.Property == TextLightBrushProperty || change.Property == RowHue.HueProperty)
            {
                Repaint();
            }
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            Repaint();
        }

        private void Repaint()
        {
            var lightBrush = GetValue(TextLightBrushProperty) ?? RowHue.FindBrush(this, "TextLightBrush");
            var light = lightBrush is ISolidColorBrush l ? RowHue.ToArgb(l.Color) : EmblemPalette.TextLight;
            Foreground = RowHue.Brush(EmblemPalette.LabelTint(light, RowHue.ToArgb(EffectiveHue)));
        }
    }
}
