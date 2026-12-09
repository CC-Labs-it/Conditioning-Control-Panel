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
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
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

    [Fact]
    public Task Tonight_is_ringed_twice_in_red_ink_round_the_number() => Run((tab, window, calendar) =>
    {
        Save(window, "chaster-calendar-ring.png");
        var tonight = (Panel)((Border)calendar.Children[4]).Child!;   // day 5 of the lock
        var first = tonight.Children.OfType<Ellipse>().Single(e => Equals(e.Tag, "tonight-ring"));
        var second = tonight.Children.OfType<global::Avalonia.Controls.Shapes.Path>().Single();
        const int tilt = -9 + (5 % 4) * 2;   // WPF Ring(seed): -9 + (seed % 4) * 2
        AssertPass(first.DefiningGeometry!, new Point(12.5, 9.5), 11.5, 8.2, tilt);
        AssertPass(second.Data!, new Point(13.2, 10), 12, 7.6, tilt + 11);
        Assert.Equal(1.9, first.StrokeThickness); Assert.Equal(0.9, first.Opacity, 3);
        Assert.Equal(1.2, second.StrokeThickness); Assert.Equal(0.5, second.Opacity, 3);
        Assert.All(new Shape[] { first, second }, p =>
        {
            Assert.Equal(Color.FromRgb(0xC8, 0x24, 0x4A), ((ISolidColorBrush)p.Stroke!).Color);
            Assert.Null(p.Fill);
            Assert.False(p.IsHitTestVisible);
            Assert.Equal(new RelativePoint(12.5 / 44, 9.5 / 44, RelativeUnit.Relative), p.RenderTransformOrigin);
        });
        // one scale for both passes, the way WPF scales the canvas that holds them: the pulse and the pop move the pair
        Assert.Same(first.RenderTransform, second.RenderTransform);
        Assert.IsType<ScaleTransform>(first.RenderTransform);
        Assert.Empty(tonight.Children.OfType<Canvas>());   // never a Canvas: the draw-in dashes every Canvas as a cross
    });

    /// <summary>A pass is WPF's EllipseGeometry(centre, rx, ry) with a RotateTransform(tilt, centre): the centre stays
    /// put and the axes turn by the tilt.</summary>
    private static void AssertPass(Geometry g, Point c, double rx, double ry, double degrees)
    {
        var e = Assert.IsType<EllipseGeometry>(g);
        Assert.Equal(c, e.Center);
        Assert.Equal(rx, e.RadiusX, 6); Assert.Equal(ry, e.RadiusY, 6);
        var m = e.Transform!.Value;
        var r = degrees * Math.PI / 180;
        Assert.Equal(c.X, m.Transform(c).X, 6); Assert.Equal(c.Y, m.Transform(c).Y, 6);
        var end = m.Transform(new Point(c.X + rx, c.Y));   // the long axis end, turned about the centre (y down, clockwise)
        Assert.Equal(c.X + rx * Math.Cos(r), end.X, 6); Assert.Equal(c.Y + rx * Math.Sin(r), end.Y, 6);
    }

    [Fact]
    public Task The_draw_in_dashes_each_bent_stroke_by_its_own_length() => Run(MotionLevel.Full, (tab, window, calendar) =>
    {
        // day 1: wobble 0, lean 0, so stroke 0 runs (10,10) -> (22,21.4) -> (34,34), WPF's Tag length
        var stroke = ((Panel)((Border)calendar.Children[0]).Child!).Children.OfType<Canvas>().Single().Children.OfType<Line>().First();
        double bent = Math.Sqrt(12 * 12 + 11.4 * 11.4) + Math.Sqrt(12 * 12 + 12.6 * 12.6);
        tab.AdvanceCalendarDraw(0);                       // the first frame: every stroke still hidden under its dash
        Assert.NotNull(stroke.StrokeDashArray);
        Assert.Equal(bent / 3, stroke.StrokeDashArray![0], 6);
        Assert.Equal(bent / 3, stroke.StrokeDashOffset, 6);
    });

    [Fact]
    public Task The_comet_eases_its_run_glows_and_pops_the_ring_as_WPF() => Run(MotionLevel.Full, (tab, window, calendar) =>
    {
        var row = tab.FindControl<Panel>("CalendarRow")!;
        Border Cell(int i) => (Border)calendar.Children[i];
        var key = Cell(calendar.Children.Count - 1); var tonight = Cell(4);
        var from = key.TranslatePoint(new Point(key.Bounds.Width / 2, key.Bounds.Height / 2), row)!.Value;
        var to = tonight.TranslatePoint(new Point(tonight.Bounds.Width * 0.3, tonight.Bounds.Height * 0.25), row)!.Value;
        tab.AdvanceCalendarMotion(10);
        tab.CalendarComet();
        var comet = row.GetLogicalDescendants().OfType<Border>().Single(b => b.Width == 8 && b.Height == 8);
        // a quarter of the way in time is an eighth of the way on WPF's quadratic ease-in-out
        tab.AdvanceCalendarMotion(10 + 0.4);
        Assert.Equal(from.X + (to.X - from.X) * 0.125 - 4, Canvas.GetLeft(comet), 3);
        Assert.Equal(from.Y + (to.Y - from.Y) * 0.125 - 4, Canvas.GetTop(comet), 3);
        if (AmbientFxCanvas.Env.AllowGlow(AmbientFxCanvas.Env.CurrentTier))
        {
            Assert.Equal(1, comet.BoxShadow.Count); var halo = comet.BoxShadow[0];
            Assert.Equal(12, halo.Blur, 3);
            Assert.Equal(Color.FromArgb(0xE6, 0xFF, 0x6B, 0x8A), halo.Color);   // CostColour at 0.9
        }
        else Assert.Equal(0, comet.BoxShadow.Count);
        Assert.Null(comet.Effect);
        // it lands: the ring rises from where the pulse left it to 1.25 by 35 % of 380 ms, and is back to the pulse after
        tab.AdvanceCalendarMotion(11.6);
        var pulse = 1 + 0.02 * (1 - Math.Cos(Math.PI * 11.6 / 2.2));
        Assert.Equal(pulse, tab.CalendarRingScale, 3);
        tab.AdvanceCalendarMotion(11.6 + 0.38 * 0.35);
        Assert.Equal(1.25, tab.CalendarRingScale, 3);
        tab.AdvanceCalendarMotion(11.6 + 0.38);
        Assert.Equal(1 + 0.02 * (1 - Math.Cos(Math.PI * 11.98 / 2.2)), tab.CalendarRingScale, 3);
    });

    [Fact]
    public Task The_sheet_flutters_on_WPF_easing() => Run(MotionLevel.Full, (tab, window, calendar) =>
    {
        tab.AdvanceCalendarMotion(0);
        tab.FlutterCalendarSheet();                       // -1.5 to -0.5 and back over 0.3 s
        tab.AdvanceCalendarMotion(0.3 * 0.45 / 2);        // half the rise: quadratic ease-out is three quarters there
        Assert.Equal(-1.5 + 1.0 * 0.75, tab.CalendarSheetAngle, 3);
        tab.AdvanceCalendarMotion(0.3 * (0.45 + 0.55 / 4));   // a quarter of the fall on a sine ease-in-out
        Assert.Equal(-0.5 - 1.0 * (1 - Math.Cos(Math.PI / 4)) / 2, tab.CalendarSheetAngle, 3);
        tab.AdvanceCalendarMotion(0.3);
        Assert.Equal(-1.5, tab.CalendarSheetAngle, 3);
    });

    private static Task Run(Action<ChasterTabView, Window, UniformGrid> body) => Run(MotionLevel.Off, body);

    private static Task Run(MotionLevel motion, Action<ChasterTabView, Window, UniformGrid> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().WithInterFont()
                .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var old = CoreSettings.Current.MotionLevel;
        CoreSettings.Current.MotionLevel = motion;   // Off: the final state, no draw-in dashes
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
        finally { window.Close(); CoreSettings.Current.MotionLevel = old; AmbientFxCanvas.Env.RaiseMotionGateChanged(); }
        return Task.CompletedTask;
    });
}
