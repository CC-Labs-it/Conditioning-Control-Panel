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
}
