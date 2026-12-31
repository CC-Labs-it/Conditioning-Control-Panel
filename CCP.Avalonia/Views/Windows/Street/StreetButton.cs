using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace ConditioningControlPanel.Avalonia.Views.Windows.Street;

/// <summary>The street's one button: a thick lip that goes down under the finger. "Quiet" is the same without a body.</summary>
internal sealed class StreetButton : Button
{
    internal enum Look { Main, Dark, Gold, Quiet }

    private readonly Border _lip, _face;
    private readonly TranslateTransform _down = new();
    private readonly ScaleTransform _swell = new();
    private readonly Look _look;
    private readonly IBrush _hot;
    private IBrush _rest;
    protected override Type StyleKeyOverride => typeof(StreetButton);

    internal StreetButton(string name, object content, Look look, Action click, double size = 21, double round = 18)
    {
        _look = look;
        var (face, lip, ink) = look switch
        {
            Look.Main => ("#FF4FA8", "#A81E68", "#FFFFFF"),
            Look.Gold => ("#FFC53D", "#A8690C", "#40210A"),
            Look.Dark => ("#4A3B6C", "#2A2044", "#E9DCFF"),
            _ => ("#00FFFFFF", "#00000000", "#BDB1D8")
        };
        _rest = Solid(face);
        _hot = look == Look.Quiet ? Solid("#17FFFFFF") : Solid(Lift(Color.Parse(face)));
        Foreground = Solid(ink);
        FontFamily = StreetText.Face;
        FontSize = size;
        FontWeight = look == Look.Quiet ? FontWeight.Medium : FontWeight.SemiBold;
        Content = content;
        Cursor = new Cursor(StandardCursorType.Hand);
        HorizontalContentAlignment = HorizontalAlignment.Center;
        VerticalContentAlignment = VerticalAlignment.Center;
        Padding = look == Look.Quiet ? new Thickness(14, 8) : new Thickness(22, 8);
        // The round letters sit high in their line.
        if (content is string && look != Look.Quiet) Padding = new Thickness(22, 8 + size * .26, 22, 8);
        RenderTransform = _swell;
        // No body, no ledge: snow would settle on the word or the icon itself.
        if (look == Look.Quiet) Overlays.SnowEdges.SetLedge(this, false);
        AutomationProperties.SetName(this, name);
        ToolTip.SetTip(this, name);
        var corner = new CornerRadius(round);
        _lip = new Border { Background = Solid(lip), CornerRadius = corner, Margin = new Thickness(0, 6, 0, 0) };
        _face = new Border
        {
            Background = _rest, CornerRadius = corner, Margin = new Thickness(0, 0, 0, look == Look.Quiet ? 0 : 6),
            BoxShadow = look == Look.Quiet ? default : BoxShadows.Parse("inset 0 3 0 0 #50FFFFFF"),
            RenderTransform = _down
        };
        Template = new FuncControlTemplate<StreetButton>((b, _) =>
        {
            var words = new ContentPresenter
            {
                Margin = _face.Margin, RenderTransform = _down,
                [!ContentPresenter.ContentProperty] = b[!ContentProperty], [!ContentPresenter.PaddingProperty] = b[!PaddingProperty],
                [!ContentPresenter.ForegroundProperty] = b[!ForegroundProperty],
                [!ContentPresenter.HorizontalContentAlignmentProperty] = b[!HorizontalContentAlignmentProperty],
                [!ContentPresenter.VerticalContentAlignmentProperty] = b[!VerticalContentAlignmentProperty]
            };
            return new Panel { Background = Brushes.Transparent, Children = { _lip, _face, words } };
        });
        Click += (_, _) => click();
    }

    private static ImmutableSolidColorBrush Solid(string hex) => new(Color.Parse(hex));
    private static ImmutableSolidColorBrush Solid(Color color) => new(color);
    private static Color Lift(Color c) => Color.FromRgb((byte)Math.Min(255, c.R * 1.1 + 6), (byte)Math.Min(255, c.G * 1.1 + 6), (byte)Math.Min(255, c.B * 1.1 + 6));

    /// <summary>A quick squash when the street itself presses the button.</summary>
    internal void Squash(double amount) { _swell.ScaleX = 1 + amount; _swell.ScaleY = 1 - amount * .8; }

    /// <summary>Marks a choice, such as the heart.</summary>
    internal void Pick(bool on, string ink)
    {
        Foreground = Solid(on ? ink : "#BDB1D8");
        _rest = Solid(on ? "#26FFFFFF" : "#00FFFFFF");
        _face.Background = _rest;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (_face == null) return;
        if (change.Property == IsPressedProperty) _down.Y = IsPressed ? _look == Look.Quiet ? 2 : 5 : 0;
        else if (change.Property == IsPointerOverProperty)
        {
            _face.Background = IsPointerOver && IsEffectivelyEnabled ? _hot : _rest;
        }
        else if (change.Property == IsEffectivelyEnabledProperty) Opacity = IsEffectivelyEnabled ? 1 : .4;
        else if (change.Property == IsFocusedProperty)
        {
            bool ring = IsFocused && Classes.Contains(":focus-visible");
            _face.BorderBrush = ring ? Brushes.White : null;
            _face.BorderThickness = new Thickness(ring ? 3 : 0);
        }
    }
}
