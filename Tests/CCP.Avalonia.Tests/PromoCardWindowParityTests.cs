using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Skia;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Lane y28 (GAPS row Y6-R): the promo card against WPF 7.4.5 Windows/PromoCardWindow.xaml(.cs) and .Parts.cs.</summary>
public sealed class PromoCardWindowParityTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    private static void Run(Action body) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var old = CoreSettings.Current.DismissedAnnouncementId;
        try { body(); }
        finally { CoreSettings.Current.DismissedAnnouncementId = old; PromoCardWindow.CloseForPanic(); }
    });

    /// <summary>WPF FitAndCentre (PromoCardWindow.xaml.cs:129-132): centred on the working area, never off its top or left.</summary>
    [Fact]
    public void A_card_is_centred_on_the_working_area_after_the_shrink()
    {
        var wpf = WpfMotionParityTests.Wpf("Windows/PromoCardWindow.xaml.cs");
        Assert.Contains("Left = wa.Left + Math.Max(0, (wa.Width - ActualWidth) / 2);", wpf);
        Assert.Contains("Top = wa.Top + Math.Max(0, (wa.Height - ActualHeight) / 2);", wpf);
        // a 1366 x 728 working area under a 40 px taskbar at the top, 125 %: a 600 x 560 dip card shrunk to fit
        Assert.Equal(new PixelPoint(308, 40 + 7), PromoCardWindow.CentreIn(new PixelRect(0, 40, 1366, 728), new Size(600, 571.2), 1.25));
        // taller than the area: pinned to its top, never above it
        Assert.Equal(new PixelPoint(100 + 50, 0), PromoCardWindow.CentreIn(new PixelRect(100, 0, 700, 500), new Size(600, 900), 1));
        Assert.Contains("Position = CentreIn(screen.WorkingArea, Bounds.Size, screen.Scaling);", WpfMotionParityTests.Head("Views/Windows/PromoCardWindow.axaml.cs"));
    }

    /// <summary>WPF PromoCardWindow.xaml:148: the close coin carries an ink cross drawn with round caps; the constructor
    /// starts the card see-through so it never shows opaque for a frame before the fade in.</summary>
    [Fact]
    public void The_close_coin_has_WPFs_ink_cross_and_the_card_starts_see_through() => Run(() =>
    {
        var wpf = WpfMotionParityTests.Wpf("Windows/PromoCardWindow.xaml");
        Assert.Contains("<Path Data=\"M 11,11 L 21,21 M 21,11 L 11,21\"", wpf);
        Assert.Contains("Opacity = 0;", WpfMotionParityTests.Wpf("Windows/PromoCardWindow.xaml.cs"));
        var card = new PromoCardWindow("a1", "For you", "Message", PromoCardWindowTests.Promo(true), () => Now);
        Assert.Equal(0, card.Opacity);
        var cross = card.FindControl<Path>("CloseCross")!;
        Assert.Equal(2.6, cross.StrokeThickness);
        Assert.Equal(PenLineCap.Round, cross.StrokeLineCap);
        Assert.Equal(new Rect(11, 11, 10, 10), cross.Data!.Bounds);
        var coin = (Grid)cross.Parent!;
        Assert.Equal(32, coin.Width);
        Assert.DoesNotContain(coin.Children, c => c is global::ConditioningControlPanel.Avalonia.Controls.IconGlyph);
    });

    /// <summary>WPF PromoCardWindow.Parts.cs:212-221: the "ends in" tag and its shadow turn -2 degrees about their top-left
    /// corners and the shadow then moves 1,2; the stamp grid holding them does not turn.</summary>
    [Fact]
    public void The_ends_in_tag_turns_about_its_top_left_like_WPF() => Run(() =>
    {
        var wpf = WpfMotionParityTests.Wpf("Windows/PromoCardWindow.Parts.cs");
        Assert.Contains("RenderTransform = new RotateTransform(-2), Child = Text(Loc.Get(\"promo_ends_in\")", wpf);
        Assert.Contains("RenderTransform = new TransformGroup { Children = { new RotateTransform(-2), new TranslateTransform(1, 2) } } });", wpf);
        var card = new PromoCardWindow("a1", "For you", "Message", PromoCardWindowTests.Promo(true), () => Now);
        var stamp = (Grid)card.FindControl<StackPanel>("CountdownPanel")!.Children[0];
        Assert.Null(stamp.RenderTransform);
        var shadow = (Border)stamp.Children[0]; var tag = (Border)stamp.Children[1];
        Assert.Equal(RelativePoint.TopLeft, shadow.RenderTransformOrigin); Assert.Equal(RelativePoint.TopLeft, tag.RenderTransformOrigin);
        Assert.Equal(-2, Assert.IsType<RotateTransform>(tag.RenderTransform).Angle);
        var group = Assert.IsType<TransformGroup>(shadow.RenderTransform);
        Assert.Equal(-2, Assert.IsType<RotateTransform>(group.Children[0]).Angle);
        var move = Assert.IsType<TranslateTransform>(group.Children[1]); Assert.Equal((1d, 2d), (move.X, move.Y));
        Assert.Equal(global::Avalonia.Layout.HorizontalAlignment.Center, tag.HorizontalAlignment);
    });
}
