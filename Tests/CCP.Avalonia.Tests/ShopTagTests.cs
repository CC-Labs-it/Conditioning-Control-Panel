using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The gold SHOP tag on every door into the shop (owner, 2026-11-17; WPF Tests ShopTagTests). Rules of its face, where it
/// rides, and the doors drawn headless at rest, hover and pressed in. Set <c>CCP_TEST_EVIDENCE_DIR</c> for the still.
/// </summary>
public class ShopTagTests
{
    [Fact]
    public void Pressed_or_held_in_wins_over_hover()
    {
        Assert.Equal(ShopTag.Look.Rest, ShopTag.LookOf(false, false, false));
        Assert.Equal(ShopTag.Look.Hot, ShopTag.LookOf(true, false, false));
        Assert.Equal(ShopTag.Look.Pressed, ShopTag.LookOf(true, true, false));
        Assert.Equal(ShopTag.Look.Pressed, ShopTag.LookOf(false, false, true));
        Assert.Equal(ShopTag.Look.Pressed, ShopTag.LookOf(true, false, true));
    }

    [Fact]
    public void The_word_lifts_on_hover_sinks_in_the_well_and_holds_still_with_Gentle()
    {
        Assert.Equal(0, ShopTag.FaceDip(ShopTag.Look.Rest, false));
        Assert.True(ShopTag.FaceDip(ShopTag.Look.Hot, false) < 0);
        Assert.True(ShopTag.FaceDip(ShopTag.Look.Pressed, false) > 0);
        foreach (var look in Enum.GetValues<ShopTag.Look>()) Assert.Equal(0, ShopTag.FaceDip(look, true));
    }

    [Fact]
    public void Every_door_into_the_shop_wears_the_tag_and_the_sheet_does_not()
    {
        var root = RepoRoot();
        string Read(string rel) => File.ReadAllText(Path.Combine(root, "CCP.Avalonia", rel));
        var launcher = Read("Views/Windows/LauncherWindow.axaml");
        int chip = launcher.IndexOf("x:Name=\"SpChip\"", StringComparison.Ordinal);
        Assert.True(chip > 0);
        Assert.InRange(launcher.IndexOf("<fx:ShopTag", chip, StringComparison.Ordinal), chip, launcher.IndexOf("</Button>", chip, StringComparison.Ordinal));
        Assert.Contains("ToolTip.Tip=\"{loc:Str shop_door_tip}\"", launcher.Substring(chip, 400));
        Assert.Contains("<fx:ShopTag x:Name=\"DoorTag\" Compact=\"True\"", Read("Views/Controls/SparkleWallet.axaml"));
        var desk = Read("Views/Windows/EmiDesk/EmiOptionsWindow.axaml");
        int counter = desk.IndexOf("x:Name=\"BtnDeskCounter\"", StringComparison.Ordinal);
        Assert.InRange(desk.IndexOf("<fx:ShopTag", counter, StringComparison.Ordinal), counter, desk.IndexOf("</Button>", counter, StringComparison.Ordinal));
        Assert.Contains("ShopTag.In(chip)", Read("Views/Controls/CounterSheetView.Chip.cs"));
        // the Prize Counter sheet itself is not a door into the shop
        foreach (var f in Directory.GetFiles(Path.Combine(root, "CCP.Avalonia", "Views", "Controls"), "CounterSheetView*.axaml"))
            Assert.DoesNotContain("ShopTag", File.ReadAllText(f));
    }

    [Fact]
    public Task The_doors_read_SHOP_at_rest_hover_and_pressed_in() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var shots = new StackPanel { Background = new SolidColorBrush(Color.FromRgb(0x16, 0x13, 0x22)), Spacing = 6 };
        var host = new Window { Width = 360, Height = 420, Content = shots };
        host.Show();
        try
        {
            // the launcher chip as LauncherWindow.axaml draws it: star, balance, tag
            double shortW = 0, longW = 0;
            foreach (var (name, balance, look) in new (string, string, ShopTag.Look)[]
                     { ("rest", "1,850", ShopTag.Look.Rest), ("hover", "1,850", ShopTag.Look.Hot), ("open", "1,850", ShopTag.Look.Pressed), ("long", "1,234,567", ShopTag.Look.Rest) })
            {
                var (chip, tag) = LauncherChip(balance);
                shots.Children.Add(new Border { Padding = new Thickness(12, 4), Child = chip, HorizontalAlignment = HorizontalAlignment.Left });
                Dispatcher.UIThread.RunJobs();
                if (look == ShopTag.Look.Pressed) CounterSheetView.PressChip(chip, true, new List<IDisposable>());
                else tag.Paint(look, animate: false);
                shots.UpdateLayout();
                Assert.True(tag.Bounds.Width > 20 && tag.Bounds.Height >= 14, $"{name}: tag {tag.Bounds.Width:0}x{tag.Bounds.Height:0}");
                Assert.Equal("SHOP", AutomationProperties.GetName(tag));
                Assert.Equal("Open the shop", ToolTip.GetTip(tag));
                if (look == ShopTag.Look.Pressed) { Assert.True(tag.PressedIn); Assert.Equal(ShopTag.Look.Pressed, tag.Shown); }
                if (name == "rest") shortW = chip.Bounds.Width;
                if (name == "long") longW = chip.Bounds.Width;
            }
            Assert.InRange(longW - shortW, 10, 45);
            Assert.True(longW < 190, $"long chip {longW:0} px");

            // the panel wallet: the compact tag on the label line, inside the text column, clear of the "?"
            foreach (var balance in new[] { "1,850", "1,234,567" })
            {
                var wallet = new SparkleWallet();
                shots.Children.Add(new Border { Padding = new Thickness(12, 4), Child = wallet, HorizontalAlignment = HorizontalAlignment.Left });
                Dispatcher.UIThread.RunJobs();
                wallet.FindControl<TextBlock>("BalanceText")!.Text = balance;
                shots.UpdateLayout();
                var tag = Assert.Single(ShopTag.In(wallet));
                Assert.True(tag.Compact);
                Assert.True(tag.Bounds.Width > 12, $"wallet tag {tag.Bounds.Width:0} px");
                Assert.True(tag.Bounds.Height <= 13, $"compact tag {tag.Bounds.Height:0} px high");
                var at = tag.TranslatePoint(new Point(tag.Bounds.Width, 0), wallet)!.Value;
                Assert.True(at.X <= wallet.Bounds.Width - 23, $"tag ends at {at.X:0} of {wallet.Bounds.Width:0}");
            }
            var pressed = new SparkleWallet();
            shots.Children.Add(new Border { Padding = new Thickness(12, 4), Child = pressed, HorizontalAlignment = HorizontalAlignment.Left });
            Dispatcher.UIThread.RunJobs();
            CounterSheetView.PressChip(pressed, true, new List<IDisposable>());
            Assert.True(ShopTag.In(pressed).Single().PressedIn);

            // EMI's desk door: the words, then the tag
            var desk = new Button { Content = ShopTag.Beside("Prize Counter"), Padding = new Thickness(12, 7), HorizontalAlignment = HorizontalAlignment.Left,
                Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xF2, 0xFA)), Background = new SolidColorBrush(Color.FromRgb(0x25, 0x25, 0x42)) };
            shots.Children.Add(new Border { Padding = new Thickness(12, 4), Child = desk, HorizontalAlignment = HorizontalAlignment.Left });
            Dispatcher.UIThread.RunJobs();
            Assert.Single(ShopTag.In(desk));

            HeadlessRendering.RenderLiveTree(host);
            if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } evidence)
            {
                Directory.CreateDirectory(evidence);
                using var frame = host.CaptureRenderedFrame();
                frame?.Save(Path.Combine(evidence, "shop-tag-doors.png"));
            }
        }
        finally { host.Close(); }
        return Task.CompletedTask;
    });

    /// <summary>The launcher wallet chip as LauncherWindow.axaml lays it out (a 34 px pill), with star, balance and tag.</summary>
    private static (Button chip, ShopTag tag) LauncherChip(string balance)
    {
        var tag = new ShopTag();
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(new SparkleStar { Height = 12, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new TextBlock { Text = balance, Margin = new Thickness(7, 0, 0, 0), FontSize = 13, FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(tag);
        var chip = new Button { Content = row, Height = 34, Padding = new Thickness(11, 0, 6, 0), CornerRadius = new CornerRadius(17),
            Background = new SolidColorBrush(Color.FromRgb(0x24, 0x1B, 0x33)), BorderBrush = new SolidColorBrush(Color.FromRgb(0x4A, 0x3A, 0x63)), BorderThickness = new Thickness(1) };
        return (chip, tag);
    }

    private static void EnsureApp()
    {
        if (Application.Current is null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
