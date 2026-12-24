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
    /// <summary>WPF Features/FeatureCard.xaml:224 and FeatureCard.xaml.cs:187: the tile's v2 pill and the shared
    /// code-built pill (favourites rail, Studio rack) both read badge_extra.</summary>
    [Fact]
    public void V2PillsReadExtraAsWpf() => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var extra = global::ConditioningControlPanel.Localization.Loc.Get("badge_extra");
        Assert.Equal(extra, new FeatureCard().FindControl<TextBlock>("TxtV2Badge")!.Text);
        var pill = FlashFeatureControl.NewV2Badge(new Thickness(0));
        Assert.Equal(extra, Assert.IsType<TextBlock>(pill.Child).Text);
    });

    /// <summary>WPF Views/Tabs/SettingsTabView.xaml:1231-1244 + :1453-1500: the browser header has eight columns, the
    /// reload/zoom cluster in its own Auto column 2 and the fold arrow alone in star column 3 (MinWidth 136), centred
    /// with Margin 8; pop out 4, webcam 5, mute 6, flexible status and badge in 7.</summary>
    [Fact]
    public void BrowserHeaderKeepsWpfsEightColumns() => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var page = new SettingsTabView();
        var reload = page.FindControl<Button>("BtnReloadBrowser")!;
        var cluster = Assert.IsType<StackPanel>(reload.Parent);
        var header = Assert.IsType<Grid>(cluster.Parent);
        Assert.Equal(8, header.ColumnDefinitions.Count);
        Assert.True(header.ColumnDefinitions[3].Width.IsStar);
        Assert.Equal(136, header.ColumnDefinitions[3].MinWidth);
        Assert.Equal(2, Grid.GetColumn(cluster));
        var fold = page.FindControl<Button>("BtnFoldBrowser")!;
        var foldHost = Assert.IsType<Panel>(fold.Parent);
        Assert.Equal(new Thickness(8, 0, 8, 0), foldHost.Margin);
        Assert.Equal(3, Grid.GetColumn(Assert.IsType<Panel>(foldHost.Parent)));
        var status = page.FindControl<TextBlock>("TxtBrowserStatus")!;
        var slot = Assert.IsType<Panel>(status.Parent);
        Assert.Equal(7, Grid.GetColumn(slot));
        Assert.Same(slot, page.FindControl<Border>("DeeperBrowserBadge")!.Parent);
        Assert.True(header.ColumnDefinitions[7].Width.IsStar);
        Assert.Equal(0, header.ColumnDefinitions[7].MinWidth);
        Assert.Equal(global::Avalonia.Media.TextTrimming.CharacterEllipsis, status.TextTrimming);
        Assert.Equal(5, Grid.GetColumn(page.FindControl<Button>("BtnWebcamTracking")!));
        Assert.Equal(6, Grid.GetColumn(page.FindControl<Button>("BtnMuteBrowser")!));
        var pop = page.FindControl<Button>("BtnPopOutBrowser")!;
        Assert.Equal(4, Grid.GetColumn(pop));
        Assert.True(header.ColumnDefinitions[4].Width.IsAuto);
        status.Text = new string('W', 250);
        header.Measure(new Size(900, 60));
        header.Arrange(new Rect(0, 0, 900, 60));
        Assert.True(pop.Bounds.Width > 0);
        Assert.True(pop.Bounds.Right <= 900);
        Assert.True(status.Bounds.Width < 900);
    });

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
