using Avalonia.Controls;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Services.UI;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

public partial class MainShellWindow
{
    internal void PaintDepthHud(Color hue)
    {
        if (Named<Border>("HudDepthTop") is { } band)
            band.Background = DepthPaint.Well(hue, DepthLaw.WellPx);
        if (Named<Border>("XpDepthTop") is { } top)
            top.Background = DepthPaint.Well(hue, 5);
        if (Named<Border>("XpDepthLeft") is { } left)
            left.Background = DepthPaint.Well(hue, 6, left: true);
    }

    /// <summary>WPF MainWindow.HudDepth.cs:35-42 (called by PaintLevelChip, MainWindow.HeroFx.cs:557): the LVL chip
    /// casts its drop band in its own colour, so a mod accent or Lockdown's crimson reaches its shadow too.</summary>
    internal void PaintHudChipDepth(Color chip)
    {
        if (Named<Border>("LevelChipDrop") is { } drop) drop.Background = ChipDropBand(chip);
    }

    /// <summary>WPF HudDropBand(DepthRules.ShadowColor(chip)): the shadow colour at the contact edge, gone at the foot.</summary>
    internal static LinearGradientBrush ChipDropBand(Color chip)
    {
        var ink = Color.FromUInt32(DepthLaw.ShadowColor(0xFF000000u | (chip.ToUInt32() & 0xFFFFFFu)));
        return new LinearGradientBrush
        {
            StartPoint = new global::Avalonia.RelativePoint(0, 0, global::Avalonia.RelativeUnit.Relative),
            EndPoint = new global::Avalonia.RelativePoint(0, 1, global::Avalonia.RelativeUnit.Relative),
            GradientStops = new GradientStops
            {
                new GradientStop(ink, 0),
                new GradientStop(Color.FromArgb(0, ink.R, ink.G, ink.B), 1),
            },
        };
    }
}
