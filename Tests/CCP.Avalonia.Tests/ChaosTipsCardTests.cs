using System.Linq;
using Avalonia.Controls;
using Avalonia.Media;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

// WPF Services/Chaos/ChaosTips.cs: accent title, body, italic flavour, gold extra, on its own dark card after 250 ms.
// The Chaos hub has no ToolTip selector of its own, so its cards carry the chrome (AttachCard). Never builds the hub.
public sealed class ChaosTipsCardTests
{
    [Fact]
    public void AttachCardCarriesWpfsCardChromeAndDelay() => AvaloniaTestDispatcher.Run(() =>
    {
        var target = new Border();
        var accent = Color.FromRgb(0x12, 0x34, 0x56);
        ChaosOverlayWindow.ChaosTips.AttachCard(target, "Title", "Body", "max: Gold", accent, "Flavour");
        var tip = Assert.IsType<ToolTip>(ToolTip.GetTip(target));
        Assert.Equal(Color.FromArgb(0xF2, 0x15, 0x12, 0x26), Assert.IsType<SolidColorBrush>(tip.Background).Color);
        Assert.Equal(Color.FromArgb(0x55, 0xFF, 0x69, 0xB4), Assert.IsType<SolidColorBrush>(tip.BorderBrush).Color);
        Assert.Equal(250, ToolTip.GetShowDelay(target));
        var lines = Assert.IsType<StackPanel>(tip.Content).Children.OfType<TextBlock>().ToList();
        Assert.Equal(new[] { "Title", "Body", "Flavour", "max: Gold" }, lines.Select(t => t.Text));
        Assert.Equal(accent, Assert.IsType<SolidColorBrush>(lines[0].Foreground).Color);
        Assert.Equal(FontWeight.Bold, lines[0].FontWeight);
        Assert.Equal(FontStyle.Italic, lines[2].FontStyle);
        Assert.Equal(Color.FromRgb(0xFF, 0xD7, 0x00), Assert.IsType<SolidColorBrush>(lines[3].Foreground).Color);
    });

    [Fact]
    public void AttachCardLeavesOutEmptyLinesAndDefaultsToPink() => AvaloniaTestDispatcher.Run(() =>
    {
        var target = new Border();
        ChaosOverlayWindow.ChaosTips.AttachCard(target, "? ? ?", null);
        var lines = Assert.IsType<StackPanel>(Assert.IsType<ToolTip>(ToolTip.GetTip(target)).Content).Children.OfType<TextBlock>().ToList();
        Assert.Equal("? ? ?", Assert.Single(lines).Text);
        Assert.Equal(Color.FromRgb(0xFF, 0x69, 0xB4), Assert.IsType<SolidColorBrush>(lines[0].Foreground).Color);
    });
}
