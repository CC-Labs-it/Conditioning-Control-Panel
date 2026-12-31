using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;

namespace CCP.Avalonia.Tests;

/// <summary>Renders a shown headless window to a PNG under C:/Projects/ccp-p9-proof/ (lane proof stills).
/// A no-op on a machine without C:/Projects (CI).</summary>
internal static class ProofStill
{
    public static void Save(Window window, string relative)
    {
        if (!System.IO.Directory.Exists("C:/Projects")) return;
        var path = System.IO.Path.Combine("C:/Projects/ccp-p9-proof", relative);
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var size = new PixelSize((int)Math.Ceiling(window.Bounds.Width), (int)Math.Ceiling(window.Bounds.Height));
        using var rtb = new RenderTargetBitmap(size, new Vector(96, 96));
        rtb.Render(window);
        rtb.Save(path);
    }

    /// <summary>One laid-out control, drawn over the app's dark page colour (a lone control has no
    /// window background behind it).</summary>
    public static void SaveControl(Control control, string relative)
    {
        if (!System.IO.Directory.Exists("C:/Projects")) return;
        var path = System.IO.Path.Combine("C:/Projects/ccp-p9-proof", relative);
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        // A label changed since the last pass would draw into its old width (a clipped button).
        (TopLevel.GetTopLevel(control) as global::Avalonia.Layout.Layoutable ?? control).UpdateLayout();
        var size = new PixelSize(Math.Max(1, (int)Math.Ceiling(control.Bounds.Width)), Math.Max(1, (int)Math.Ceiling(control.Bounds.Height)));
        using var rtb = new RenderTargetBitmap(size, new Vector(96, 96));
        rtb.Render(control);
        using var ms = new System.IO.MemoryStream();
        rtb.Save(ms);
        ms.Position = 0;
        using var src = SkiaSharp.SKBitmap.Decode(ms);
        using var dst = new SkiaSharp.SKBitmap(src.Width, src.Height);
        using (var canvas = new SkiaSharp.SKCanvas(dst))
        {
            canvas.Clear(new SkiaSharp.SKColor(0x1A, 0x1A, 0x2E));
            canvas.DrawBitmap(src, 0, 0);
        }
        using var img = SkiaSharp.SKImage.FromBitmap(dst);
        using var png = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        System.IO.File.WriteAllBytes(path, png.ToArray());
    }
}
