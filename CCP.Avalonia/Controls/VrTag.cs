using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using ConditioningControlPanel.Localization;

namespace ConditioningControlPanel.Avalonia.Controls;

/// <summary>
/// PORTED from ConditioningControlPanel/Controls/VrTag.cs (7.4.7, lane zvr-doors). The small "VR" tag on every in-app list
/// row of a catalogue video that has VR (owner 2026-12-10: "add also a VR support tag on the catalogue entries and wherever
/// we show the video in app in a list"). One control, so the catalogue picker, the Deeper library and the companion's video
/// links wear the same mark. Code-only and IMMUTABLE brushes (WPF froze them): it sits in list templates that are rebuilt
/// often, and a mutable static brush first touched off the UI thread breaks every render (AGENTS.md 1209 trap). Whether a
/// row has VR is <see cref="Services.Vr.VrIndexService.HasVr"/>. Words <c>vr_tag</c> and <c>vr_tag_tooltip</c>, live-bound.
/// </summary>
public sealed class VrTag : Border
{
    internal static readonly IBrush Fill = new ImmutableSolidColorBrush(Color.FromArgb(0x33, 0x5F, 0xE3, 0xFF));
    internal static readonly IBrush Rim = new ImmutableSolidColorBrush(Color.FromRgb(0x5F, 0xE3, 0xFF));
    internal static readonly IBrush Ink = new ImmutableSolidColorBrush(Color.FromRgb(0xC8, 0xF6, 0xFF));

    public VrTag()
    {
        Background = Fill;
        BorderBrush = Rim;
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(6);
        Padding = new Thickness(5, 0, 5, 1);
        Margin = new Thickness(6, 0, 0, 0);
        VerticalAlignment = VerticalAlignment.Center;
        UseLayoutRounding = true;   // WPF SnapsToDevicePixels
        var text = new TextBlock
        {
            FontSize = 10,
            FontWeight = FontWeight.Bold,
            Foreground = Ink,
            VerticalAlignment = VerticalAlignment.Center,
        };
        text.Bind(TextBlock.TextProperty, new Binding("[vr_tag]") { Source = LocalizationManager.Instance, Mode = BindingMode.OneWay });
        Child = text;
        this.Bind(ToolTip.TipProperty, new Binding("[vr_tag_tooltip]") { Source = LocalizationManager.Instance, Mode = BindingMode.OneWay });
    }

    /// <summary>A tag that shows only when <paramref name="hasVr"/>; collapsed otherwise.</summary>
    public static VrTag For(bool hasVr) => new() { IsVisible = hasVr };
}
