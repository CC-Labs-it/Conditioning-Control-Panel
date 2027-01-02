using System;
using System.Runtime.InteropServices;
using Avalonia;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>Read the pointer relative to one live overlay on the AppKit thread.
/// No input monitor, event tap, keyboard or desktop-wide coordinate conversion.</summary>
internal static class MacPointer
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public double X, Y; }

    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern NativePoint Mouse(nint window, nint selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern NativePoint ConvertPoint(nint view, nint selector, NativePoint point, nint fromView);

    // Avalonia input regions are half-open rectangles in the overlay's own pixels.
    // Converting from window coordinates avoids adding a Retina scale to a
    // negative display origin or applying the primary screen's scale twice.
    internal static PixelPoint? Local(double x, double y, Size size, double scale, bool flipped)
    {
        if (!flipped) y = size.Height - y;
        if (!(x >= 0 && y >= 0 && x < size.Width && y < size.Height && scale > 0) ||
            !(x * scale <= int.MaxValue && y * scale <= int.MaxValue)) return null;
        return new PixelPoint((int)Math.Floor(x * scale), (int)Math.Floor(y * scale));
    }

    internal static PixelPoint? Read(nint window, Size size, double scale)
    {
        if (window == 0 || !MacOverlay.Available) return null;
        var view = MacOverlayNative.Get(window, MacOverlayNative.ContentView);
        if (view == 0) return null;
        var point = Mouse(window, MacOverlayNative.MouseLocation);
        var local = ConvertPoint(view, MacOverlayNative.ConvertFromWindow, point, 0);
        return Local(local.X, local.Y, size, scale, MacOverlayNative.Flag(view, MacOverlayNative.Flipped));
    }
}
