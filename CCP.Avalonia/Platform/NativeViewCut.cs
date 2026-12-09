using System;
using System.Runtime.InteropServices;
using Avalonia.Platform;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// Cut a game's native web view out of its window and put it back (WPF <c>Controls/GameCounterSheet.cs</c> Cut / Thaw): an
/// EMPTY shape on the view's own native window, so it draws nothing and takes no click while staying mapped and visible to
/// its engine (the page keeps running, as on WPF, and pauses itself through its counter door; hiding the view instead would
/// fire the page's own visibilitychange handlers). Windows: <c>SetWindowRgn</c> with an empty region on the WebView2 host
/// HWND, exactly as WPF does. Linux (X11, and Wayland through XWayland, the only way this head runs there): an empty
/// bounding and input shape on the WebKitGTK window the adapter reparents into ours (XShape, libXext).
/// </summary>
internal static class NativeViewCut
{
    /// <summary>True when the view was cut (or put back); false when this platform handle has no native window to shape.</summary>
    internal static bool Apply(IPlatformHandle? handle, bool cut)
    {
        if (handle == null || handle.Handle == IntPtr.Zero) return false;
        try
        {
            if (OperatingSystem.IsWindows() && handle.HandleDescriptor == "HWND")
                return Win32Overlay.SetWindowRegion(handle.Handle, cut ? Array.Empty<global::Avalonia.PixelRect>() : null);
            if (OperatingSystem.IsLinux() && handle.HandleDescriptor == "XID")
                return X11Shape(handle.Handle, cut);
        }
        catch (Exception ex) { Log.Debug("GameCut: {What} failed: {E}", cut ? "cut" : "uncut", ex.Message); }
        return false;
    }

    private const int ShapeBounding = 0, ShapeInput = 2, ShapeSet = 0, Unsorted = 0;
    private static IntPtr _display;
    private static bool _noDisplay;

    [DllImport("libX11.so.6")] private static extern IntPtr XOpenDisplay(IntPtr name);
    [DllImport("libX11.so.6")] private static extern int XFlush(IntPtr display);
    [DllImport("libXext.so.6")] private static extern void XShapeCombineRectangles(IntPtr display, IntPtr window, int kind, int x, int y, IntPtr rects, int count, int op, int ordering);
    [DllImport("libXext.so.6")] private static extern void XShapeCombineMask(IntPtr display, IntPtr window, int kind, int x, int y, IntPtr pixmap, int op);

    /// <summary>Our own connection (UI thread only): shapes are server state, so any client may set them on the window.</summary>
    private static bool X11Shape(IntPtr window, bool cut)
    {
        if (_noDisplay) return false;
        if (_display == IntPtr.Zero && (_display = XOpenDisplay(IntPtr.Zero)) == IntPtr.Zero) { _noDisplay = true; return false; }
        foreach (var kind in new[] { ShapeBounding, ShapeInput })
        {
            if (cut) XShapeCombineRectangles(_display, window, kind, 0, 0, IntPtr.Zero, 0, ShapeSet, Unsorted);
            else XShapeCombineMask(_display, window, kind, 0, 0, IntPtr.Zero, ShapeSet);   // None: the window's own shape again
        }
        XFlush(_display);
        return true;
    }
}
