using System;
using System.IO;
using Avalonia;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit c31 items 15 to 17: the gaze cursor is WPF GazeDebugCursorService's keyed, virtual-screen overlay,
/// drawn with WPF's sprite numbers (GazeDebugCursorService.cs:370-445).</summary>
public sealed class GazeDebugCursorOverlayTests
{
    private static void Setup()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    [Fact]
    public void Keys_HoldTheOverlayUntilTheLastIsReleased_AndPanicDropsThemAll() => AvaloniaTestDispatcher.Run(() =>
    {
        Setup();
        var make = (GazeDebugCursor.MakeClickThrough, GazeDebugCursor.IsTransparent);
        GazeDebugCursor.IsTransparent = _ => true;
        GazeDebugCursor.MakeClickThrough = _ => true;
        try
        {
            GazeDebugCursor.Show(GazeDebugCursor.VerifyKey);
            var cursor = Assert.IsType<GazeDebugCursor>(GazeDebugCursor.Active);
            GazeDebugCursor.Show(GazeDebugCursor.DebugToggleKey);
            Assert.Same(cursor, GazeDebugCursor.Active);
            GazeDebugCursor.Hide(GazeDebugCursor.DebugToggleKey);   // the Lab toggle off keeps Verify's cursor (WPF :112-121)
            Assert.Same(cursor, GazeDebugCursor.Active);
            GazeDebugCursor.Hide(GazeDebugCursor.VerifyKey);
            Assert.Null(GazeDebugCursor.Active);

            GazeDebugCursor.Show(GazeDebugCursor.BubbleTestKey);
            GazeDebugCursor.Show(GazeDebugCursor.DebugToggleKey);
            GazeDebugCursor.CloseActive();   // panic and revoke
            Assert.Null(GazeDebugCursor.Active);
            Assert.False(GazeDebugCursor.IsShowing(GazeDebugCursor.BubbleTestKey));
            Assert.False(GazeDebugCursor.IsShowing(GazeDebugCursor.DebugToggleKey));

            bool opened = false;
            GazeDebugCursor.MakeClickThrough = w =>
            {
                opened = w.IsVisible;
                w.Opened += (_, _) => opened = true;
                return false;
            };
            GazeDebugCursor.Show(GazeDebugCursor.VerifyKey);
            Assert.False(opened);
            Assert.Null(GazeDebugCursor.Active);
            Assert.False(GazeDebugCursor.IsShowing(GazeDebugCursor.VerifyKey));

            bool checkedWhenVisible = false;
            GazeDebugCursor.MakeClickThrough = _ => true;
            GazeDebugCursor.IsTransparent = w => { checkedWhenVisible = w.IsVisible; return false; };
            GazeDebugCursor.Show(GazeDebugCursor.VerifyKey);
            Assert.True(checkedWhenVisible);
            Assert.Null(GazeDebugCursor.Active);
            Assert.False(GazeDebugCursor.IsShowing(GazeDebugCursor.VerifyKey));
        }
        finally { GazeDebugCursor.CloseActive(); (GazeDebugCursor.MakeClickThrough, GazeDebugCursor.IsTransparent) = make; }
    });

    [Fact]
    public void Overlay_SpansTheVirtualScreen_AndMapsGazeThroughTheCalibratedMonitor() => AvaloniaTestDispatcher.Run(() =>
    {
        Setup();
        var make = (GazeDebugCursor.MakeClickThrough, GazeDebugCursor.IsTransparent);
        GazeDebugCursor.IsTransparent = _ => true;
        var calibration = WebcamTracker.Instance.Calibration;
        GazeDebugCursor.MakeClickThrough = _ => true;
        try
        {
            GazeDebugCursor.ShowCursor();
            var cursor = Assert.IsType<GazeDebugCursor>(GazeDebugCursor.Active);
            var span = GazeDebugCursor.VirtualScreen(cursor);
            Assert.Equal(span, cursor.SpanPx);
            foreach (var s in cursor.Screens.All) Assert.True(span.Contains(s.Bounds), s.Bounds.ToString());
            var screen = cursor.Screens.Primary!;
            WebcamTracker.Instance.Calibration = new WebcamCalibrationData
            {
                MonitorBounds = new MonitorBoundsRecord { X = screen.Bounds.X, Y = screen.Bounds.Y, DpiScale = 2 }
            };
            cursor.Move(new Point(30, 40));
            var scale = cursor.RenderScaling > 0 ? cursor.RenderScaling : 1;
            var expected = new Point((30 * 2 + screen.Bounds.X - cursor.Position.X) / scale, (40 * 2 + screen.Bounds.Y - cursor.Position.Y) / scale);
            Assert.Equal(expected, cursor.DotPosition);
        }
        finally
        {
            GazeDebugCursor.CloseActive();
            (GazeDebugCursor.MakeClickThrough, GazeDebugCursor.IsTransparent) = make;
            WebcamTracker.Instance.Calibration = calibration;
        }
    });

    /// <summary>The WPF numbers, read back from pixels: bloom to 3.2 r (none past it), body 1.6 r at 190, white core,
    /// white rim at r, an additive comet behind the dot. The old Avalonia dot had a 26 px 190-alpha bloom and a 3 px core.</summary>
    [Fact]
    public void Dot_And_Trail_DrawWithWpfSpriteNumbers()
    {
        const int size = 160;
        using var surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        var trail = new GazeCursorTrail();
        trail.Tick(0, (20, 120));
        trail.Tick(.05, (50, 110));
        trail.Tick(.05, (80, 80));
        GazeDebugCursor.CursorDrawing.Draw(canvas, new[] { trail[0], trail[1], trail[2] }, 80, 80, locked: false);
        using var image = surface.Snapshot();
        using var bitmap = SKBitmap.FromImage(image);
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            using var big = new SKBitmap(size * 3, size * 3);
            using (var bc = new SKCanvas(big)) { bc.Clear(new SKColor(0x20, 0x18, 0x28)); bc.DrawBitmap(bitmap, new SKRect(0, 0, size * 3, size * 3)); }
            using var data = big.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(Path.Combine(dir, "gaze-cursor-dot.png"), data.ToArray());
        }
        var centre = bitmap.GetPixel(80, 80);
        Assert.True(centre.Alpha == 255 && centre.Green > 200 && centre.Blue > 200, centre.ToString());   // white-hot core
        var bloom = bitmap.GetPixel(80, 80 - 20);   // past the body, inside the 25.6 px bloom
        Assert.InRange(bloom.Alpha, (byte)4, (byte)30);
        Assert.True(bloom.Red > bloom.Green, bloom.ToString());   // pink tint
        Assert.Equal(0, bitmap.GetPixel(80, 80 - 28).Alpha);   // nothing past the bloom
        var rimPixel = bitmap.GetPixel(80 + 8, 80);
        Assert.True(rimPixel.Green > 150, rimPixel.ToString());   // white rim
        var comet = bitmap.GetPixel(50, 110);
        Assert.True(comet.Alpha > 0 && comet.Red >= comet.Blue, comet.ToString());   // the comet in the body tint
        var off = bitmap.GetPixel(5, 5);
        Assert.Equal(0, off.Alpha);
    }
}
