using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Models;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The Chaster calendar's three marks drawn with WPF's numbers (Views/Tabs/ChasterTabView.xaml.cs 7.4.5): a served day's
/// cross bends through a middle point (:653-685), a day still to serve is stamped with the padlock art through an
/// opacity mask (:616-621, :740-749), and the key day is a tilted gold foil sticker with the key pressed in (:704-738).
/// Stills go to CCP_TEST_EVIDENCE_DIR.
/// </summary>
public sealed class ChasterCalendarMarksTests
{
    private static readonly DateTime Today = new(2026, 5, 13);

    [Fact]
    public Task A_served_day_is_two_bent_marker_strokes_and_a_splat() => Run((tab, window, calendar) =>
    {
        var start = Today.AddDays(-4);
        var served = calendar.Children.OfType<Border>().Take(4).ToArray();
        for (int n = 0; n < served.Length; n++)
        {
            var seed = n + 1;   // the day number
            var cross = ((Panel)served[n].Child!).Children.OfType<Canvas>().Single();
            var strokes = cross.Children.OfType<Line>().ToArray();
            Assert.Equal(2, strokes.Length);
            int wobble = (seed % 3) - 1, lean = ((seed * 7) % 5) - 2;
            double a = 10 + lean * 0.5, b = 44 - 10 - lean * 0.5, mid = 22;
            var mids = new[] { new Point(mid + wobble * 0.8, mid - 0.6), new Point(mid - wobble * 0.7, mid + 0.8) };
            Assert.Equal(new Point(a, a + wobble), strokes[0].StartPoint);
            Assert.Equal(new Point(b, b - wobble), strokes[0].EndPoint);
            Assert.Equal(new Point(b - lean * 0.4, a), strokes[1].StartPoint);
            Assert.Equal(new Point(a + lean * 0.4, b), strokes[1].EndPoint);
            var thin = new Pen(Brushes.Black, 0.2);
            for (int s = 0; s < 2; s++)
            {
                var g = strokes[s].DefiningGeometry!;
                Assert.True(g.StrokeContains(thin, mids[s]), $"day {seed} stroke {s} passes through WPF's bend");
                Assert.Equal(3, strokes[s].StrokeThickness);
                Assert.Equal(0.9, strokes[s].Opacity, 3);
                Assert.Equal(PenLineCap.Round, strokes[s].StrokeLineCap);
                Assert.Equal(PenLineJoin.Round, strokes[s].StrokeJoin);
                Assert.Equal(Color.FromRgb(0xC8, 0x24, 0x4A), ((ISolidColorBrush)strokes[s].Stroke!).Color);
            }
            var splat = cross.Children.OfType<Ellipse>().Single();
            Assert.Equal(4.6, splat.Width); Assert.Equal(4.2, splat.Height);
            Assert.Equal(strokes[1].EndPoint.X - 2.3 + lean * 0.3, Canvas.GetLeft(splat), 3);
            Assert.Equal(strokes[1].EndPoint.Y - 2.1 + wobble * 0.4, Canvas.GetTop(splat), 3);
        }
    });

    [Fact]
    public Task A_day_to_serve_is_stamped_with_the_padlock_art() => Run((tab, window, calendar) =>
    {
        var later = (Border)calendar.Children[5];   // the day after tonight
        var stamp = ((Panel)later.Child!).Children.OfType<Rectangle>().Single();
        Assert.Equal(8, stamp.Width); Assert.Equal(11, stamp.Height);
        Assert.Equal(0.5, stamp.Opacity, 3);
        Assert.Equal(Color.FromRgb(0x24, 0x1A, 0x2E), ((ISolidColorBrush)stamp.Fill!).Color);
        Assert.Equal(HorizontalAlignment.Right, stamp.HorizontalAlignment);
        Assert.Equal(VerticalAlignment.Bottom, stamp.VerticalAlignment);
        Assert.Equal(new Thickness(0, 0, 5, 4), stamp.Margin);
        var mask = Assert.IsAssignableFrom<IImageBrush>(stamp.OpacityMask);
        Assert.Equal(Stretch.Uniform, mask.Stretch);
        var art = Assert.IsAssignableFrom<Bitmap>(mask.Source);
        Assert.Equal(new PixelSize(152, 213), art.PixelSize);   // Assets/features/chaster_padlock_o.png, WPF's PadlockArt
        Assert.Empty(((Panel)later.Child!).Children.OfType<global::ConditioningControlPanel.Avalonia.Controls.IconGlyph>());
    });

    [Fact]
    public Task The_key_day_is_a_tilted_gold_foil_sticker() => Run((tab, window, calendar) =>
    {
        Save(window, "chaster-calendar-marks.png");
        var key = (Border)calendar.Children[^1];
        var sticker = ((Panel)key.Child!).Children.OfType<Border>().Single();
        Assert.Equal(30, sticker.Width); Assert.Equal(19, sticker.Height);
        Assert.Equal(new CornerRadius(4), sticker.CornerRadius);
        Assert.Equal(new Thickness(0.8), sticker.BorderThickness);
        Assert.Equal(Color.FromArgb(0x80, 0xFF, 0xF4, 0xC0), ((ISolidColorBrush)sticker.BorderBrush!).Color);
        Assert.Equal(-7, ((RotateTransform)sticker.RenderTransform!).Angle);
        var foil = Assert.IsAssignableFrom<ILinearGradientBrush>(sticker.Background);
        Assert.Equal(new[] { (Color.FromRgb(0xFF, 0xF0, 0xB0), 0.0), (Color.FromRgb(0xE0, 0xB0, 0x52), 0.45),
                (Color.FromRgb(0xB8, 0x86, 0x2E), 0.8), (Color.FromRgb(0xF3, 0xD2, 0x7A), 1.0) },
            foil.GradientStops.Select(s => (s.Color, s.Offset)).ToArray());
        Assert.Equal(new RelativePoint(0, 0, RelativeUnit.Relative), foil.StartPoint);
        Assert.Equal(new RelativePoint(1, 1, RelativeUnit.Relative), foil.EndPoint);
        // WPF's DropShadowEffect (black, blur 4, depth 1 at 315 degrees, 0.4) is a BoxShadow here: no Effect on a tile
        Assert.Null(sticker.Effect);
        Assert.Equal(1, sticker.BoxShadow.Count); var shadow = sticker.BoxShadow[0];
        Assert.Equal(4, shadow.Blur, 3);
        Assert.Equal(Math.Cos(Math.PI / 4), shadow.OffsetX, 3);
        Assert.Equal(Math.Sin(Math.PI / 4), shadow.OffsetY, 3);
        Assert.Equal(Color.FromArgb(0x66, 0, 0, 0), shadow.Color);
        var glyph = Assert.IsType<global::Avalonia.Controls.Shapes.Path>(sticker.Child);
        Assert.Equal(20, glyph.Width); Assert.Equal(8, glyph.Height);
        Assert.Equal(Stretch.Uniform, glyph.Stretch);
        Assert.Equal(0.85, glyph.Opacity, 3);
        Assert.Equal(Color.FromRgb(0x4A, 0x32, 0x10), ((ISolidColorBrush)glyph.Fill!).Color);
        var keyBounds = glyph.Data!.Bounds;   // WPF's KeyGlyph: the bow and the bit
        Assert.Equal(0, keyBounds.X, 2); Assert.Equal(0, keyBounds.Y, 2); Assert.Equal(42, keyBounds.Width, 2); Assert.Equal(16, keyBounds.Height, 2);
    });

    private static void Save(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        HeadlessRendering.RenderLiveTree(window);
        using var frame = window.CaptureRenderedFrame();
        frame?.Save(System.IO.Path.Combine(dir, name));
    }

    private static Task Run(Action<ChasterTabView, Window, UniformGrid> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().WithInterFont()
                .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var old = CoreSettings.Current.MotionLevel;
        CoreSettings.Current.MotionLevel = MotionLevel.Off;   // the final state, no draw-in dashes
        var tab = new ChasterTabView();
        var window = new Window { Content = tab, Width = 1100, Height = 1400 };
        try
        {
            window.Show();
            // four served days, tonight, three to serve, then the key square
            tab.BuildCalendar((Today.AddDays(-4), Today.AddDays(3)), Today);
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            body(tab, window, tab.FindControl<UniformGrid>("Calendar")!);
        }
        finally { window.Close(); CoreSettings.Current.MotionLevel = old; }
        return Task.CompletedTask;
    });
}
