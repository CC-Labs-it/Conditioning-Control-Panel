using Avalonia;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Controls.Billboard;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Lane y28 (GAPS row Y12-R, BillboardCardHost.Fx read whole): WPF paints the board's sparks additively.</summary>
public sealed class BillboardSparkBlendTests
{
    [Fact]
    public void Sparks_add_their_light_like_WPF()
    {
        Assert.Contains("using var paint = new SKPaint { IsAntialias = true, BlendMode = SKBlendMode.Plus };",
            WpfMotionParityTests.Wpf("Controls/Billboard/BillboardCardHost.Fx.cs"));
        using var surface = SKSurface.Create(new SKImageInfo(20, 20, SKColorType.Bgra8888, SKAlphaType.Premul));
        surface.Canvas.Clear(new SKColor(0x40, 0x10, 0x30));
        var half = Color.FromArgb(128, 200, 40, 120);
        BillboardCardHost.PaintSparks(surface.Canvas, new[] { (new Point(10, 10), 6d, half), (new Point(10, 10), 6d, half) });
        using var img = surface.Snapshot(); using var pm = img.PeekPixels();
        var c = pm.GetPixelColor(10, 10);
        // Plus: the card's own colour plus each spark's premultiplied light (0x40 + 2 x 100), clipped at 255
        Assert.Equal(255, c.Red);
        Assert.InRange(c.Green, 0x10 + 2 * 20 - 2, 0x10 + 2 * 20 + 2);
        Assert.InRange(c.Blue, 0x30 + 2 * 60 - 2, 0x30 + 2 * 60 + 2);
    }
}
