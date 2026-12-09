using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.EmiDesk;
using ConditioningControlPanel.Services.Safety;
using Xunit;

namespace CCP.Avalonia.Tests;

// The three glass painters that drew differently from WPF 7.4.5 (EmiChannels.cs video and rain,
// EmiChannels.Reruns.cs scanlines). Set CCP_P9_STILLS_DIR to also write a still of each.
public class EmiGlassPainterParityTests
{
    private static readonly string? StillsDir = Environment.GetEnvironmentVariable("CCP_P9_STILLS_DIR");

    private static void Still(Control host, string name)
    {
        if (string.IsNullOrEmpty(StillsDir)) return;
        Directory.CreateDirectory(StillsDir);
        int w = (int)Math.Ceiling(host.Width), h = (int)Math.Ceiling(host.Height);
        if (host.Parent == null)
        {
            host.Measure(new Size(w, h));
            host.Arrange(new Rect(0, 0, w, h));
        }
        using var bmp = new RenderTargetBitmap(new PixelSize(w * 2, h * 2), new Vector(192, 192));
        bmp.Render(host);
        bmp.Save(System.IO.Path.Combine(StillsDir, name + ".png"));
    }

    // WPF new LinearGradientBrush(plum, rose, 45): end point (cos 45, sin 45), not the far corner.
    [Fact]
    public Task VideoStripGradientEndsWhereWpfsFortyFiveDegreeBrushDoes() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        LifecycleTestPump.Setup();
        var ctor = typeof(EmiDeskWindow.VideoPainter).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Single();
        var painter = (EmiDeskWindow.VideoPainter)ctor.Invoke(new object[] { 152.0, 137.0, "C:/videos/pink_hour.mp4" });
        var canvas = new Canvas { Width = 152, Height = 137, ClipToBounds = true };
        painter.Attach(canvas);
        painter.Tick(0);
        var brush = Assert.IsType<LinearGradientBrush>(canvas.Children.OfType<Rectangle>().First().Fill);
        Assert.Equal(new RelativePoint(0, 0, RelativeUnit.Relative), brush.StartPoint);
        Assert.Equal(Math.Cos(Math.PI / 4), brush.EndPoint.Point.X, 6);
        Assert.Equal(Math.Sin(Math.PI / 4), brush.EndPoint.Point.Y, 6);
        Assert.Equal(RelativeUnit.Relative, brush.EndPoint.Unit);
        Still(canvas, "video-152");
        return Task.CompletedTask;
    });

    // WPF Reruns Scanlines: a black band half the pitch tall every max(2, round(2 ky)) px.
    [Fact]
    public Task RerunsScanlinesAreHalfThePitchOnABigGlass() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        LifecycleTestPump.Setup();
        foreach (var (w, h, pitch) in new[] { (152.0, 137.0, 2.0), (304.0, 274.0, 4.0) })
        {
            var canvas = new Canvas { Width = w, Height = h, ClipToBounds = true };
            var painter = new RerunsPainter(canvas, new RerunsPainter.Tape("2026-12-01", "pink_hour", "S"));
            painter.Tick(1200);
            var lines = canvas.Children.OfType<Rectangle>()
                .Where(r => r.Fill is ISolidColorBrush b && b.Color == Colors.Black && Math.Abs(r.Opacity - .2) < 1e-9).ToList();
            Assert.Equal((int)Math.Ceiling(h / pitch), lines.Count);
            Assert.All(lines.Take(lines.Count - 1), r => Assert.Equal(pitch / 2, r.Height, 6));
            Still(canvas, $"reruns-{w:0}");
        }
        return Task.CompletedTask;
    });

    // WPF RainPainter: each drop starts at Rng.NextDouble() * (h + size), never the i * 37 staircase.
    [Fact]
    public Task RainDropsStartAtRandomHeightsLikeWpf()
    {
        var root = Directory.CreateTempSubdirectory("emi-rain-offsets-").FullName;
        return AvaloniaTestDispatcher.RunAsync(() =>
        {
            LifecycleTestPump.Setup();
            var saved = (CoreSettings.ServiceProvider, CorePaths.EffectiveAssetsProvider, EmiState.Current.BedtimeUntil);
            var settings = new SettingsService();
            CoreSettings.ServiceProvider = () => settings;
            CorePaths.EffectiveAssetsProvider = () => root;
            var desk = new EmiDeskWindow();
            try
            {
                var images = Directory.CreateDirectory(System.IO.Path.Combine(root, "images"));
                foreach (var (name, color) in new[] { ("a", Colors.HotPink), ("b", Colors.MediumPurple), ("c", Colors.Gold), ("d", Colors.Teal) })
                {
                    using var tile = new RenderTargetBitmap(new PixelSize(40, 40));
                    var fill = new Border { Width = 40, Height = 40, Background = new SolidColorBrush(color) };
                    fill.Measure(new Size(40, 40)); fill.Arrange(new Rect(0, 0, 40, 40));
                    tile.Render(fill);
                    tile.Save(System.IO.Path.Combine(images.FullName, name + ".png"));
                }
                PanicAftermath.EndQuiet(); EmiLineEngine.Instance.ResetForTests();
                EmiState.Current.BedtimeUntil = DateTime.MinValue;
                CoreSettings.Current.EmiDeskGlass = true;
                CoreSettings.Current.GentleVisuals = true;   // no glitch frames, so the drops are placed at once
                desk.Show(); Dispatcher.UIThread.RunJobs();
                for (int i = 0; desk.Transiting && i < 150; i++) { System.Threading.Thread.Sleep(20); Dispatcher.UIThread.RunJobs(); }
                desk.CancelChain();   // an idle fidget that happened to start on show would refuse the channel
                Assert.True(desk.TryShowRainChannel(), $"visible={desk.IsVisible} presenting={desk.PresentationActive} transiting={desk.Transiting} " +
                    $"chain={desk.ChainLive} hold={EmiLineEngine.Instance.HoldActive} glass={CoreSettings.Current.EmiDeskGlass} " +
                    $"bedtime={EmiLineEngine.BedtimeSet} images={EmiGifRain.Images().Count}");
                var drops = desk.GlassHost.Children.OfType<Image>().ToList();
                Assert.True(drops.Count >= 5);
                double height = desk.GlassHost.Height;
                int staircase = drops.Select((d, i) => Math.Abs(Canvas.GetTop(d) - ((i * 37) % (height + 40) - 20)) < 0.5 ? 1 : 0).Sum();
                Assert.True(staircase < drops.Count, "every drop sat on the old i * 37 staircase");
                Assert.All(drops, d => Assert.InRange(Canvas.GetTop(d), -20, height + 20));
                // The desk window renders nothing into a bitmap headless, so the still copies the glass as laid out.
                var copy = new Canvas { Width = desk.GlassHost.Width, Height = height, ClipToBounds = true, Background = Brush.Parse("#0E0E1C") };
                foreach (var d in drops)
                {
                    var img = new Image { Source = d.Source, Width = d.Width, Height = d.Height, Stretch = d.Stretch, Opacity = d.Opacity };
                    Canvas.SetLeft(img, Canvas.GetLeft(d)); Canvas.SetTop(img, Canvas.GetTop(d));
                    copy.Children.Add(img);
                }
                Still(copy, "rain-glass");
            }
            finally
            {
                PanicAftermath.EndQuiet(); desk.ShutDown(); EmiLineEngine.Instance.ResetForTests();
                (CoreSettings.ServiceProvider, CorePaths.EffectiveAssetsProvider, EmiState.Current.BedtimeUntil) = saved;
                try { Directory.Delete(root, true); } catch { }
            }
            return Task.CompletedTask;
        });
    }
}
