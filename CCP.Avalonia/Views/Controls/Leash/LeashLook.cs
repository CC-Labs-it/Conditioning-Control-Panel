// PORTED from WPF Controls/Leash/LeashLook.cs:51-227: the leash cards' chunky buttons, segmented switch, mono
// caption and line icons, so the own card in the friends drawer draws as WPF's does.
using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using F = ConditioningControlPanel.Avalonia.Views.Controls.FriendsDrawer;

namespace ConditioningControlPanel.Avalonia.Views.Controls.Leash;

internal static class LeashLook
{
    internal enum Tone { Pink, Gold, Mint, Red, Ghost }

    internal static readonly IBrush InkBrush = new ImmutableSolidColorBrush(Color.FromRgb(0x1B, 0x10, 0x26));
    private static readonly IBrush Rim = new ImmutableSolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
    private static readonly IBrush SwitchGround = new ImmutableSolidColorBrush(Color.FromRgb(0x24, 0x18, 0x38));
    private static readonly IBrush SwitchOn = new ImmutableSolidColorBrush(Color.FromRgb(0x3A, 0x28, 0x5C));

    // WPF LeashLook.cs:53-60.
    private static (Color Top, Color Bottom, IBrush Ink) Colors(Tone t) => t switch
    {
        Tone.Gold => (Color.FromRgb(0xFF, 0xE3, 0xA0), Color.FromRgb(0xFF, 0xCF, 0x6B), InkBrush),
        Tone.Mint => (Color.FromRgb(0xA8, 0xFF, 0xE6), Color.FromRgb(0x5F, 0xFF, 0xD0), InkBrush),
        Tone.Red => (Color.FromRgb(0xFF, 0x8A, 0x9E), Color.FromRgb(0xFF, 0x5F, 0x7A), Brushes.White),
        Tone.Ghost => (Color.FromRgb(0x2E, 0x20, 0x46), Color.FromRgb(0x26, 0x1A, 0x3C), F.Muted),
        _ => (Color.FromRgb(0xFF, 0x8C, 0xC6), Color.FromRgb(0xFF, 0x5F, 0xB4), InkBrush),
    };

    internal static IBrush Gradient(Color top, Color bottom) => new ImmutableLinearGradientBrush(
        new[] { new ImmutableGradientStop(0, top), new ImmutableGradientStop(1, bottom) },
        startPoint: new RelativePoint(0, 0, RelativeUnit.Relative), endPoint: new RelativePoint(0, 1, RelativeUnit.Relative));

    /// <summary>WPF LeashLook.Chunky (:64-101): a lit top, a 33FFFFFF rim, radius 11, padding 8,7 (5,8,5,7 stacked),
    /// Display SemiBold words, hover keeps the body, and a soft glow of the foot colour (12 px, 0.35). The glow is
    /// the button presenter's own box shadow, never an Effect (P82).</summary>
    internal static Button Chunky(string text, Tone tone, string? icon = null, bool stacked = false, double size = 13)
    {
        var (top, bottom, ink) = Colors(tone);
        var body = Gradient(top, bottom);
        var sp = new StackPanel { Orientation = stacked ? Orientation.Vertical : Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        if (icon != null)
        {
            var ic = Icon(icon, ink, stacked ? 20 : 15);
            ic.Margin = stacked ? new Thickness(0, 0, 0, 3) : new Thickness(0, 0, 6, 0);
            ic.HorizontalAlignment = HorizontalAlignment.Center;
            ic.VerticalAlignment = VerticalAlignment.Center;
            sp.Children.Add(ic);
        }
        var label = new TextBlock
        {
            Text = text, FontFamily = F.Display, FontWeight = FontWeight.SemiBold, FontSize = size, Foreground = ink,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        sp.Children.Add(stacked ? new Viewbox { Child = label, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly } : label);
        var b = F.Pill(sp, body, ink, "", Rim, body);
        b.CornerRadius = new CornerRadius(11);
        b.Padding = stacked ? new Thickness(5, 8, 5, 7) : new Thickness(8, 7, 8, 7);
        b.HorizontalContentAlignment = HorizontalAlignment.Center;
        if (tone != Tone.Ghost)
        {
            var glow = new BoxShadows(new BoxShadow { Blur = 12, Color = Color.FromArgb((byte)Math.Round(0.35 * 255), bottom.R, bottom.G, bottom.B) });
            b.Styles.Add(new Style(x => x.OfType<Button>().Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"))
            { Setters = { new Setter(ContentPresenter.BoxShadowProperty, glow) } });
        }
        return b;
    }

    /// <summary>WPF LeashLook.Segmented (:136-168): a 241838 tray (radius 10, padding 3) of equal pills, the picked one
    /// 3A285C with a Line2 rim, Segoe UI SemiBold words (Text on, Muted off), each tagged tag:i(:on).</summary>
    internal static Border Segmented(IReadOnlyList<string> labels, int selected, Action<int> onPick, string tag, double size = 12.5)
    {
        var g = new UniformGrid { Columns = labels.Count };
        for (int i = 0; i < labels.Count; i++)
        {
            int idx = i;
            bool on = i == selected;
            var words = new TextBlock
            {
                Text = labels[i], FontSize = size, FontWeight = FontWeight.SemiBold, FontFamily = F.Body,
                Foreground = on ? F.Text : F.Muted, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var b = F.Pill(words, on ? SwitchOn : Brushes.Transparent, F.Text, tag + ":" + i + (on ? ":on" : ""), on ? F.Line2 : Brushes.Transparent);
            b.CornerRadius = new CornerRadius(8);
            b.Padding = new Thickness(4, 6, 4, 6);
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment = HorizontalAlignment.Center;
            b.Margin = new Thickness(i == 0 ? 0 : 1.5, 0, i == labels.Count - 1 ? 0 : 1.5, 0);
            b.Click += (_, _) => onPick(idx);
            g.Children.Add(b);
        }
        return new Border { Background = SwitchGround, CornerRadius = new CornerRadius(10), Padding = new Thickness(3), Tag = tag, Child = g };
    }

    /// <summary>WPF LeashLook.Caption (:171-175): upper case, 9.5 mono SemiBold, Dim unless told.</summary>
    internal static TextBlock Caption(string text, IBrush? fg = null) =>
        F.Label(text.ToUpperInvariant(), 9.5, fg ?? F.Dim, F.Mono, FontWeight.SemiBold);

    // WPF LeashLook.cs:187-205: (path data, filled, stroke width) per icon in a 24 unit box, the whole table
    // (the gate card, the drawer cards and the holder cards all draw through Icon below).
    private static readonly Dictionary<string, (string Data, bool Fill, double Stroke)[]> Icons = new()
    {
        ["lock"] = new[] { ("M8,10 L16,10 A3,3 0 0 1 19,13 L19,18 A3,3 0 0 1 16,21 L8,21 A3,3 0 0 1 5,18 L5,13 A3,3 0 0 1 8,10 Z", true, 0.0), ("M8,10 V7 A4,4 0 0 1 16,7 V10", false, 2.4) },
        ["eye"] = new[] { ("M2,12 C2,12 6,5 12,5 C18,5 22,12 22,12 C22,12 18,19 12,19 C6,19 2,12 2,12 Z", false, 2.0), ("M8.8,12 A3.2,3.2 0 1 0 15.2,12 A3.2,3.2 0 1 0 8.8,12 Z", true, 0.0) },
        ["scissors"] = new[] { ("M3,6 A3,3 0 1 0 9,6 A3,3 0 1 0 3,6 Z", false, 2.0), ("M3,18 A3,3 0 1 0 9,18 A3,3 0 1 0 3,18 Z", false, 2.0), ("M8.5,7.5 L20,18 M8.5,16.5 L20,6", false, 2.0) },
        ["star"] = new[] { ("M12,2 L15,8.5 L22,9.3 L16.8,14.1 L18.2,21.1 L12,17.6 L5.8,21 L7.2,14 L2,9.3 L9,8.5 Z", true, 0.0) },
        ["bolt"] = new[] { ("M13,2 L4,14 L11,14 L10,22 L19,10 L12,10 Z", true, 0.0) },
        ["scale"] = new[] { ("M12,3 V21 M5,7 H19 M5,7 L2,14 H8 Z M19,7 L16,14 H22 Z", false, 2.0) },
        ["link"] = new[] { ("M6,8 H9 A4,4 0 0 1 9,16 H6 A4,4 0 0 1 6,8 Z", false, 2.2), ("M15,8 H18 A4,4 0 0 1 18,16 H15 A4,4 0 0 1 15,8 Z", false, 2.2) },
        ["hand"] = new[] { ("M7,11 V5 A1.5,1.5 0 0 1 10,5 V10 V3 A1.5,1.5 0 0 1 13,3 V10 V4 A1.5,1.5 0 0 1 16,4 V11 V7 A1.5,1.5 0 0 1 19,7 V14 A7,7 0 0 1 12,21 H11 A7,7 0 0 1 5.5,18.3 L3,14.5 A1.5,1.5 0 0 1 5.3,12.6 Z", true, 0.0) },
        ["play"] = new[] { ("M7,4 V20 L20,12 Z", true, 0.0) },
        ["bubble"] = new[] { ("M3,12 A8,8 0 1 0 19,12 A8,8 0 1 0 3,12 Z", false, 2.0), ("M6,9 A2,2 0 1 0 10,9 A2,2 0 1 0 6,9 Z", true, 0.0) },
        ["spiral"] = new[] { ("M12,12 A1.5,1.5 0 1 1 13.5,13.5 A3,3 0 1 1 16.5,10.5 A4.5,4.5 0 1 1 12,6 A6,6 0 1 1 6,12", false, 2.0) },
        ["task"] = new[] { ("M6,3 H18 A2,2 0 0 1 20,5 V19 A2,2 0 0 1 18,21 H6 A2,2 0 0 1 4,19 V5 A2,2 0 0 1 6,3 Z", false, 2.0), ("M8,12 L11,15 L16,9", false, 2.2) },
        ["moon"] = new[] { ("M20,14.5 A8.5,8.5 0 1 1 9.5,4 A7,7 0 0 0 20,14.5 Z", true, 0.0) },
        ["heart"] = new[] { ("M12,21 C5,16 2,12.5 2,8.5 A5,5 0 0 1 12,6.2 A5,5 0 0 1 22,8.5 C22,12.5 19,16 12,21 Z", true, 0.0) },
        ["panic"] = new[] { ("M12,2 A10,10 0 1 0 12.01,2 Z", false, 2.2), ("M12,7 V13 M12,16.5 V17", false, 2.6) },
        ["clock"] = new[] { ("M12,2 A10,10 0 1 0 12.01,2 Z", false, 2.0), ("M12,6 V12 L16,14", false, 2.2) },
    };

    /// <summary>WPF LeashLook.Icon (:207-227): the mockup's line icon, drawn in a 24 box and scaled to <paramref name="size"/>.</summary>
    internal static Control Icon(string name, IBrush brush, double size)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };
        if (Icons.TryGetValue(name, out var parts))
            foreach (var (data, fill, stroke) in parts)
            {
                var p = new Path { Data = Geometry.Parse(data), StrokeJoin = PenLineJoin.Round, StrokeLineCap = PenLineCap.Round };
                if (fill) p.Fill = brush;
                else { p.Stroke = brush; p.StrokeThickness = stroke; }
                canvas.Children.Add(p);
            }
        return new Viewbox { Width = size, Height = size, Child = canvas, Tag = "leash-icon:" + name };
    }
}
