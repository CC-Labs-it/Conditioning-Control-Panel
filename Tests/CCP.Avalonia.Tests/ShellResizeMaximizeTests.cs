using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>User bug: "can't scale it by dragging the sides; no resize arrow; full screen looks very
/// bad". WPF: WindowChrome ResizeBorderThickness=5 (MainWindow/MainWindow.xaml:36) and a Viewbox over the
/// 1585x901 DesignCanvas (MainWindow/MainWindow.xaml:146).</summary>
// Shared dispatcher/settings snapshots must remain exclusive across async lifecycle turns.
[Collection(RunsAloneCollection.Name)]
public sealed class ShellResizeMaximizeTests
{
    [Theory]
    [InlineData(2, 400, WindowEdge.West, StandardCursorType.LeftSide)]
    [InlineData(998, 400, WindowEdge.East, StandardCursorType.RightSide)]
    [InlineData(500, 2, WindowEdge.North, StandardCursorType.TopSide)]
    [InlineData(500, 798, WindowEdge.South, StandardCursorType.BottomSide)]
    [InlineData(2, 2, WindowEdge.NorthWest, StandardCursorType.TopLeftCorner)]
    [InlineData(998, 8, WindowEdge.NorthEast, StandardCursorType.TopRightCorner)]
    [InlineData(8, 798, WindowEdge.SouthWest, StandardCursorType.BottomLeftCorner)]
    [InlineData(998, 798, WindowEdge.SouthEast, StandardCursorType.BottomRightCorner)]
    public void EdgeHitZones(double x, double y, WindowEdge edge, StandardCursorType cursor)
    {
        Assert.Equal(edge, MainShellWindow.EdgeAt(new Point(x, y), new Size(1000, 800)));
        Assert.Equal(cursor, MainShellWindow.CursorFor(edge));
    }

    [Fact]
    public void InteriorIsNotAnEdge() => Assert.Null(MainShellWindow.EdgeAt(new Point(500, 400), new Size(1000, 800)));

    private static MainShellWindow Open()
    {
        LifecycleTestPump.Setup();
        var w = new MainShellWindow();
        w.Show();
        w.MinWidth = w.MinHeight = 0;
        return w;
    }

    private static (Point Tl, Point Br) CanvasRect(MainShellWindow w)
    {
        var c = w.Named<Grid>("DesignCanvas")!;
        return (c.TranslatePoint(new Point(0, 0), w)!.Value,
                c.TranslatePoint(new Point(c.Bounds.Width, c.Bounds.Height), w)!.Value);
    }

    // WPF MainWindow.xaml:146: <Viewbox Stretch="Fill"> over the 1585x901 DesignCanvas, unnamed, so no code ever
    // changes it. At every window shape the canvas covers the window exactly, stretched on each axis on its own.
    [Theory]
    [InlineData(1600, 910)]    // the design shape
    [InlineData(1920, 1080)]   // 16:9
    [InlineData(1680, 1050)]   // 16:10
    [InlineData(1024, 768)]    // 4:3
    [InlineData(2560, 1080)]   // 21:9
    [InlineData(1113, 1979)]   // a portrait maximize
    [InlineData(1131, 620)]    // the window's floor
    public async Task CanvasFillsTheWindowAtEveryShapeAsWpf(double width, double height)
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            var w = Open();
            try
            {
                Dispatcher.UIThread.RunJobs();
                var box = w.Named<Viewbox>("ShellViewbox")!;
                // The window's own work-area fit clamps a headless window to its screen, so the shell's root is
                // laid out at the shape directly: that is the size the Viewbox is handed on a real screen.
                var root = w.Named<Grid>("RootGrid")!;
                root.Measure(new Size(width, height));
                root.Arrange(new Rect(0, 0, width, height));
                Assert.Equal(Stretch.Fill, box.Stretch);
                Assert.Equal(StretchDirection.Both, box.StretchDirection);
                var c = w.Named<Grid>("DesignCanvas")!;
                var tl = c.TranslatePoint(new Point(0, 0), root)!.Value;
                var br = c.TranslatePoint(new Point(c.Bounds.Width, c.Bounds.Height), root)!.Value;
                Assert.Equal(0, tl.X, 0); Assert.Equal(0, tl.Y, 0);
                Assert.Equal(width, br.X, 0); Assert.Equal(height, br.Y, 0);
                SaveFrame(root, width, height, $"ShellScale-{width}x{height}");
            }
            finally { w.Close(); Dispatcher.UIThread.RunJobs(); }
            return Task.CompletedTask;
        });
    }

    private static void SaveFrame(Visual root, double width, double height, string name)
    {
        var dir = System.Environment.GetEnvironmentVariable("CCP_Q5_PROOF_DIR");
        if (string.IsNullOrEmpty(dir)) return;
        System.IO.Directory.CreateDirectory(dir);
        // Half size keeps the still small; the shape is what is being looked at.
        using var rtb = new global::Avalonia.Media.Imaging.RenderTargetBitmap(
            new PixelSize((int)(width / 2), (int)(height / 2)), new Vector(48, 48));
        rtb.Render(root);
        rtb.Save(System.IO.Path.Combine(dir, name + ".png"));
    }

    [Fact]
    public async Task EdgesStayAtTheWindowEdge()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            var w = Open();
            try
            {
                w.Width = 1113; w.Height = 1979;
                w.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                w.UpdateLayout();
                var (_, br) = CanvasRect(w);

                // The edge bands sit on the WINDOW edge, which is also the canvas edge under Fill.
                w.MouseDown(new Point(500, 1977), MouseButton.Left);
                w.MouseUp(new Point(500, 1977), MouseButton.Left);
                Assert.Equal(WindowEdge.South, w.LastResizeEdge);
                Assert.Equal(1979, br.Y, 0);
                w.MouseDown(new Point(1111, 1500), MouseButton.Left);
                w.MouseUp(new Point(1111, 1500), MouseButton.Left);
                Assert.Equal(WindowEdge.East, w.LastResizeEdge);

                // Maximized: no resize edges at all.
                w.WindowState = WindowState.Maximized;
                w.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                w.UpdateLayout();
                Assert.Equal(WindowState.Maximized, w.WindowState);
                var edge = w.Bounds.Size;
                w.MouseDown(new Point(2, edge.Height / 2), MouseButton.Left);
                w.MouseUp(new Point(2, edge.Height / 2), MouseButton.Left);
                Assert.Equal(WindowEdge.East, w.LastResizeEdge);   // unchanged: the West press did not resize
            }
            finally { w.Close(); Dispatcher.UIThread.RunJobs(); }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task SizeFloorsClampToTheWorkArea()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            var w = Open();                  // design floors captured on open: 1131 x 620
            try
            {
                w.RelaxSizeFloorsTo(1113, 560);
                Assert.Equal(1113, w.MinWidth);
                Assert.Equal(560, w.MinHeight);
                w.RelaxSizeFloorsTo(3000, 3000);  // a bigger screen: back to the design floors, never above
                Assert.Equal(1131, w.MinWidth);
                Assert.Equal(620, w.MinHeight);
            }
            finally { w.Close(); Dispatcher.UIThread.RunJobs(); }
            return Task.CompletedTask;
        });
    }
}
