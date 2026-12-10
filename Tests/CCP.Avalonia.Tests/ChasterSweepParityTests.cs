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
            var sheetPaper = tab.FindControl<StackPanel>("SheetBody")!.Children.OfType<Border>().Single();   // the paper sits in the body since the pin joined the rotated sheet (e56f12fcd0)
            // WPF :523-525: the shadow falls from the whole body, torn edge included, not from the paper alone (audit c36 #24).
            Assert.Equal(0, sheetPaper.BoxShadow.Count);
            var sheetShadow = tab.FindControl<Border>("SheetShadow")!;
            var sheetPanel = tab.FindControl<Panel>("Sheet")!;
            Assert.True(sheetPanel.Children.IndexOf(sheetShadow) < sheetPanel.Children.IndexOf(tab.FindControl<StackPanel>("SheetBody")!));
            Assert.InRange(sheetShadow.Margin.Top, 0.1, 8.9);   // its top edge inside the 9 px torn strip
            var drop = sheetShadow.BoxShadow[0];
            Assert.Equal(14, drop.Blur);
            Assert.Equal(4, System.Math.Round(System.Math.Sqrt(drop.OffsetX * drop.OffsetX + drop.OffsetY * drop.OffsetY), 1));
            Assert.Equal(Color.FromArgb(0x73, 0, 0, 0), drop.Color);
            Assert.Null(tab.FindControl<Panel>("Sheet")!.Effect);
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

    // Proof stills for lane y25 (C:/Projects/ccp-p9-proof/y25/ when C:/Projects exists): the account chip with a
    // frozen flake, and the consent card mid-rise and settled.
    [Fact]
    public void Y25StillsForTheProofFolder() => AvaloniaTestDispatcher.Run(() =>
    {
        if (!System.IO.Directory.Exists("C:/Projects")) return;
        const string dir = "C:/Projects/ccp-p9-proof/y25";
        System.IO.Directory.CreateDirectory(dir);
        var (w, tab) = Shown();
        var oldTime = ChasterTabView.ArrivalTime;
        try
        {
            void Shot(Control c, string name)
            {
                Dispatcher.UIThread.RunJobs();
                w.UpdateLayout();
                var size = new PixelSize(System.Math.Max(1, (int)System.Math.Ceiling(c.Bounds.Width * 2)), System.Math.Max(1, (int)System.Math.Ceiling(c.Bounds.Height * 2)));
                using var bmp = new global::Avalonia.Media.Imaging.RenderTargetBitmap(size, new Vector(192, 192));
                bmp.Render(c);
                bmp.Save(System.IO.Path.Combine(dir, name + ".png"));
            }
            tab.FindControl<Control>("AccountStrip")!.IsVisible = true;
            tab.FindControl<TextBlock>("TxtAccountLock")!.Text = "Self-lock";
            var left = tab.FindControl<TextBlock>("TxtAccountLeft")!;
            left.Text = "2h 10m";
            left.IsVisible = true;
            tab.FindControl<Control>("AccountFrozen")!.IsVisible = true;
            Shot(tab.FindControl<Control>("BtnChasterSite")!, "chaster-01-account-chip-frozen");

            var clock = new StillClock();
            ChasterTabView.ArrivalTime = clock;
            tab.StepArrival(); clock.Now += System.TimeSpan.FromSeconds(2).Ticks; tab.StepArrival();
            tab.FindControl<Control>("MenuPanel")!.IsVisible = true;
            var consent = tab.FindControl<Border>("ConsentCard")!;
            consent.IsVisible = true;
            typeof(ChasterTabView).GetMethod("FxConsentShown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(tab, null);
            clock.Now += System.TimeSpan.FromMilliseconds(90).Ticks; tab.StepArrival();
            Shot(consent, "chaster-02-consent-card-rising-90ms");
            clock.Now += System.TimeSpan.FromSeconds(1).Ticks; tab.StepArrival();
            Shot(consent, "chaster-03-consent-card-settled");
        }
        finally { ChasterTabView.ArrivalTime = oldTime; w.Close(); }
    });

    private sealed class StillClock : System.TimeProvider
    {
        internal long Now = 1_000_000;
        public override long GetTimestamp() => Now;
        public override long TimestampFrequency => global::System.TimeSpan.TicksPerSecond;
    }

    /// <summary>WPF ChasterTabView.xaml.cs:954 + xaml:366: a frozen lock reads "❄ 2h" in the 12 px Consolas line, so one
    /// Consolas space (1126/2048 em = 6.6 px) parts the flake from the time; the line itself sits 8 px off the lock name.</summary>
    [Fact]
    public void TheFrozenFlakeSitsOneConsolasSpaceBeforeTheTime() => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var tab = new ChasterTabView();
        var flake = tab.FindControl<Control>("AccountFrozen")!;
        var left = tab.FindControl<TextBlock>("TxtAccountLeft")!;
        var lockName = tab.FindControl<TextBlock>("TxtAccountLock")!;
        lockName.Text = "Self-lock";
        left.Text = "2h 10m";
        flake.IsVisible = left.IsVisible = true;
        var row = Assert.IsType<StackPanel>(flake.Parent);
        row.Measure(Size.Infinity);
        row.Arrange(new Rect(row.DesiredSize));
        // Layout rounding snaps the 6.6 px to the nearest whole pixel; the old -4 margin gave 4.
        Assert.InRange(left.Bounds.X - flake.Bounds.Right, 6.5, 7.0);
        Assert.Equal(8, flake.Bounds.X - lockName.Bounds.Right, 1);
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
