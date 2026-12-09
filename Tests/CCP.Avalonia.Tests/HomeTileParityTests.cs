using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The Home mosaic tiles' fixed numbers, each pinned to the WPF 7.4.5 line it copies.</summary>
public sealed class HomeTileParityTests
{
    /// <summary>WPF Features/FeatureCard.xaml:135-141 (commit ce1b27b996): the on ring overhangs the content clip,
    /// 6.5 thick at radius 13 with Margin -1.5, so 5 px show and no art sits outside it beside the V2 corner.</summary>
    [Fact]
    public void SingleTileRingOverhangsTheClipAsWpf() => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var card = new FeatureCard();
        var ring = card.FindControl<Border>("ActiveBorder")!;
        Assert.Equal(new Thickness(6.5), ring.BorderThickness);
        Assert.Equal(new CornerRadius(13), ring.CornerRadius);
        Assert.Equal(new Thickness(-1.5), ring.Margin);
    });

    /// <summary>WPF Views/Tabs/SettingsTabView.xaml:1690-1691 (audio card Padding 10,9, bottom Margin 12) and
    /// :2093-2095 (marquee top margin 10).</summary>
    [Fact]
    public void HomeAudioCardAndMarqueeSpacingAreWpfs() => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var page = new SettingsTabView();
        var audio = page.FindControl<Border>("HomeAudioCard")!;
        Assert.Equal(new Thickness(10, 9), audio.Padding);
        Assert.Equal(new Thickness(0, 0, 0, 12), audio.Margin);
        Assert.Equal(new Thickness(5, 10, 5, 0), page.FindControl<Border>("MarqueeBanner")!.Margin);
    });

    /// <summary>WPF Features/FeatureCard.xaml:109-117,152-158: the single tile's title is 13.5 and the locked "Lvl N" 12.</summary>
    [Fact]
    public void SingleTileTextSizesAreWpfs() => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var card = new FeatureCard();
        Assert.Equal(13.5, card.FindControl<TextBlock>("TxtTitle")!.FontSize);
        Assert.Equal(12, card.FindControl<TextBlock>("TxtLockLabel")!.FontSize);
    });

    /// <summary>WPF Features/SplitFeatureCard.xaml:106-107,146-147 and SplitFeatureCard.xaml.cs:71 (commit 06e57befeb,
    /// ce1b27b996): each half's ring is a 5 px stroke inset 2.5, so its outer edge lands on the card edge.</summary>
    [Fact]
    public void SplitTileRingsAreFivePixelsInsetTwoAndAHalf() => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var card = new SplitFeatureCard();
        Assert.Equal(5, card.FindControl<Path>("ActiveRingA")!.StrokeThickness);
        Assert.Equal(5, card.FindControl<Path>("ActiveRingB")!.StrokeThickness);
        var inset = typeof(SplitFeatureCard).GetField("RingInset", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.Equal(2.5, (double)inset.GetRawConstantValue()!);
    });
}
