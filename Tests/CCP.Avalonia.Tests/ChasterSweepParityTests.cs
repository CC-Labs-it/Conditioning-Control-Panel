using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Lane q9's Chaster sweep: each value is the WPF ChasterTabView.xaml / ChasterImportConfirmDialog.xaml line cited.</summary>
public sealed class ChasterSweepParityTests
{
    private static (Window w, ChasterTabView tab) Shown()
    {
        ShellTestPlatform.Ensure();
        var tab = new ChasterTabView();
        var w = new Window { Width = 1200, Height = 1600, Content = tab };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        return (w, tab);
    }

    /// <summary>WPF :110-133: a CirceLink is 12 px muted text in 4,2 padding (Unlink keeps its own 10,2, pink and SemiBold, :374-376).</summary>
    [Fact]
    public void CirceLinksAreWpfsTwelvePixelTextLinks() => AvaloniaTestDispatcher.Run(() =>
    {
        var (w, tab) = Shown();
        try
        {
            foreach (var name in new[] { "BtnHowItWorks", "BtnResetPrices", "BtnLimits" })
            {
                var b = tab.FindControl<Button>(name)!;
                Assert.Equal(12, b.FontSize);
                Assert.Equal(new Thickness(4, 2), b.Padding);
                Assert.IsType<string>(b.Content);
            }
            var unlink = tab.FindControl<Button>("BtnAccountUnlink")!;
            Assert.Equal(12, unlink.FontSize);
            Assert.Equal(new Thickness(10, 2), unlink.Padding);
            Assert.Equal(FontWeight.SemiBold, unlink.FontWeight);
            Assert.Equal(Color.Parse("#FF8FA3"), Assert.IsAssignableFrom<ISolidColorBrush>(unlink.Foreground).Color);
        }
        finally { w.Close(); }
    });

    /// <summary>WPF :342-357 (site chip), :584 (clock row), :590-601 (lock pick), :463-470 (tag eyebrow hole and amount),
    /// :240-246 (fact glyph opacity), :525-527 (calendar sheet shadow).</summary>
    [Fact]
    public void HeroPartsCarryWpfsNumbers() => AvaloniaTestDispatcher.Run(() =>
    {
        var (w, tab) = Shown();
        try
        {
            var site = tab.FindControl<Button>("BtnChasterSite")!;
            site.ApplyTemplate();
            var chip = site.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Chip");
            Assert.Equal(26, chip.Height);
            Assert.Equal(new CornerRadius(13), chip.CornerRadius);
            Assert.Equal(new Thickness(0, -6, 0, 0), tab.FindControl<StackPanel>("HeroClockRow")!.Margin);
            var combo = tab.FindControl<ComboBox>("CmbLock")!;
            Assert.Equal(320, combo.Width);
            Assert.Equal(48, combo.MinHeight);
            var pill = tab.FindControl<Border>("UseLockPill")!;
            Assert.Equal(new Thickness(1.5), pill.BorderThickness);
            Assert.Equal(new CornerRadius(12), pill.CornerRadius);
            Assert.Same(pill, tab.FindControl<Button>("BtnUseLock")!.Parent);
            Assert.Equal(new Thickness(0, 2, 0, 0), tab.FindControl<TextBlock>("TxtTagAmount")!.Margin);
            var hole = tab.FindControl<Button>("PaperTag")!.GetLogicalDescendants().OfType<Ellipse>().Single();
            Assert.Equal(9, hole.Width);
            Assert.Equal(1.4, hole.StrokeThickness);
            Assert.Equal(0.9, tab.FindControl<TextBlock>("TxtFactCap1")!.Opacity);
            Assert.Equal(0.9, tab.FindControl<TextBlock>("TxtFactCap2")!.Opacity);
            var sheetPaper = tab.FindControl<StackPanel>("Sheet")!.Children.OfType<Border>().Single();
            Assert.Equal(14, sheetPaper.BoxShadow[0].Blur);
            Assert.Null(tab.FindControl<StackPanel>("Sheet")!.Effect);
        }
        finally { w.Close(); }
    });

    /// <summary>WPF :870-905: the consent card sits in LinkedPanel after the added row, before the menu, CirceCard's 20,16.</summary>
    [Fact]
    public void ConsentCardSitsAboveTheMenuAsWpf() => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var tab = new ChasterTabView();
        var consent = tab.FindControl<Border>("ConsentCard")!;
        var menu = tab.FindControl<StackPanel>("MenuPanel")!;
        Assert.Same(menu, consent.Parent);
        Assert.Equal(0, menu.Children.IndexOf(consent));
        Assert.Equal(new Thickness(20, 16), consent.Padding);
        Assert.Equal(new Thickness(0, 0, 0, 14), consent.Margin);
    });

    /// <summary>WPF ChasterImportConfirmDialog.xaml:37-90: 6 px corners, padding 18,12 and 24,12.</summary>
    [Fact]
    public void ImportDialogButtonsAreWpfsSixPixelPills() => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var dlg = new ChasterImportConfirmDialog();
        dlg.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            foreach (var (name, pad) in new[] { ("BtnSkip", new Thickness(18, 12)), ("BtnAllow", new Thickness(24, 12)) })
            {
                var b = dlg.FindControl<Button>(name)!;
                Assert.Equal(pad, b.Padding);
                var border = b.GetVisualDescendants().OfType<Border>().Single(x => x.Name == "border");
                Assert.Equal(new CornerRadius(6), border.CornerRadius);
            }
        }
        finally { dlg.Close(); }
    });
}
