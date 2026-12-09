using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The second-pass audit's unconfirmed numbers outside Home, each where a WPF 7.4.5 player sees it.</summary>
public sealed class SecondPassNumbersTests
{
    /// <summary>WPF ChasterTabView.xaml:447 hangs the tag in the 380 px art column at Margin -8,0,0,14, so its left edge
    /// is 388 in from the hero's right; this head aligns the 164 px tag right, so the right margin is 388 - 164 = 224.
    /// WPF :700 and :710 put the 14 px after the receipt and none above the clock row.</summary>
    [Fact]
    public void ChasterTagAndClockRowSitWhereWpfPutsThem() => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var tab = new ChasterTabView();
        var tag = tab.FindControl<Button>("PaperTag")!;
        Assert.Equal(global::Avalonia.Layout.HorizontalAlignment.Right, tag.HorizontalAlignment);
        Assert.Equal(164, tag.Width);
        Assert.Equal(new Thickness(0, 0, 380 + 8 - 164, 14), tag.Margin);
        Assert.Equal(380, tab.FindControl<Grid>("HeroArtPlate")!.Width);
        Assert.Equal(new Thickness(0, 0, 0, 14), tab.FindControl<Grid>("AddedRow")!.Margin);
        Assert.Equal(new Thickness(0, 0, 0, 14), tab.FindControl<Border>("ReceiptHost")!.Margin);
        // WPF ChasterTabView.xaml:428,630,654: the hero's 10 px bottom margin is the whole gap; LinkedPanel has none.
        Assert.Equal(new Thickness(0, 0, 0, 10), tab.FindControl<Border>("HeroCard")!.Margin);
        Assert.Equal(default, tab.FindControl<StackPanel>("NumbersPanel")!.Margin);
    });

    /// <summary>WPF Windows/AnnouncementPopup.xaml:104-108: the message is 15 on a 24 line.</summary>
    [Fact]
    public void AnnouncementMessageIsFifteenOnTwentyFour() => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var popup = new AnnouncementPopup("q9", "T", "M", null, null);
        try
        {
            var message = popup.FindControl<TextBlock>("TxtMessage")!;
            Assert.Equal(15, message.FontSize);
            Assert.Equal(24, message.LineHeight);
        }
        finally { popup.Close(); }
    });

    /// <summary>WPF DeeperTabView.xaml:109-131 + :146-160: every row menu item wears DeeperMenuItemStyle, a 4 px-corner
    /// row with 12,6 padding at 12 px.</summary>
    [Fact]
    public void DeeperRowMenuItemsWearTheDeeperMenuItemStyle() => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var tab = new DeeperTabView();
        var theme = Assert.IsType<ControlTheme>(tab.FindResource("DeeperMenuItemStyle"));
        Assert.Equal(typeof(MenuItem), theme.TargetType);
        var item = new MenuItem { Header = "x", Theme = theme };
        var host = new Window { Content = new StackPanel { Children = { item } } };
        try
        {
            host.Show();
            var bd = item.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "bd");
            Assert.Equal(new CornerRadius(4), bd.CornerRadius);
            Assert.Equal(new Thickness(12, 6), bd.Padding);
            Assert.Equal(12, item.FontSize);
        }
        finally { host.Close(); }
    });
}
