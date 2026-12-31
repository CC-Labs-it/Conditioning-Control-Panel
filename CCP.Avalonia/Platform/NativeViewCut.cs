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
/// <para>
/// WPF shapes the web view's HWND, a direct child of the window. Avalonia hosts every native view inside a holder window of
/// its own (Win32NativeControlHost.DumbWindow / X11NativeControlHost.DumbWindow, the attachment's <c>_holder</c>, with the
/// view moved to its (0, 0) at the same size), and that holder is the direct child here: shaped alone, the view would leave
/// the holder whole over the window, taking the clicks the scrim should get. So given the window's own handle (<c>top</c>),
/// every window from the view up to, never including, the window gets the same shape; without it, or when the walk does not
/// reach it, the view's own window alone, as before.
/// </para>
/// </summary>
internal static class NativeViewCut
{
    /// <summary>True when the view was cut (or put back); false when this platform handle has no native window to shape.</summary>
    internal static bool Apply(IPlatformHandle? handle, bool cut, IPlatformHandle? top = null)
    {
        if (handle == null || handle.Handle == IntPtr.Zero) return false;
        try
        {
            if (OperatingSystem.IsWindows() && handle.HandleDescriptor == "HWND")
                return Every(ShapeTargets(handle.Handle, top, h => GetAncestor(h, GaParent)),
                    h => Win32Overlay.SetWindowRegion(h, cut ? Array.Empty<global::Avalonia.PixelRect>() : null));
            if (OperatingSystem.IsLinux() && handle.HandleDescriptor == "XID" && EnsureDisplay())
                return Every(ShapeTargets(handle.Handle, top, X11Parent), w => X11Shape(w, cut));
        }
        catch (Exception ex) { Log.Debug("GameCut: {What} failed: {E}", cut ? "cut" : "uncut", ex.Message); }
        return false;
    }

    /// <summary>
    /// Shape a native view to <paramref name="rects"/> (device pixels in its own window; empty = nothing shows; null = its
    /// whole window again): the counter sheet's page as it slides, rounded and cut at the bar line (WPF CounterSheetView
    /// ApplyRegion). Windows: <c>SetWindowRgn</c> on the WebView2 host HWND and its holder, as WPF on its child HWND. Linux
    /// (X11, and Wayland through XWayland): the bounding and input shape of the WebKitGTK window and its holder. False when
    /// this handle has no window to shape.
    /// </summary>
    internal static bool Shape(IPlatformHandle? handle, global::Avalonia.PixelRect[]? rects, IPlatformHandle? top = null)
    {
        if (handle == null || handle.Handle == IntPtr.Zero) return false;
        try
        {
            if (OperatingSystem.IsWindows() && handle.HandleDescriptor == "HWND")
                return Every(ShapeTargets(handle.Handle, top, h => GetAncestor(h, GaParent)), h => Win32Overlay.SetWindowRegion(h, rects));
            if (OperatingSystem.IsLinux() && handle.HandleDescriptor == "XID" && EnsureDisplay())
                return Every(ShapeTargets(handle.Handle, top, X11Parent),
                    w => rects == null ? X11Shape(w, cut: false) : X11ShapeRects(w, rects));
        }
        catch (Exception ex) { Log.Debug("SheetShape: failed: {E}", ex.Message); }
        return false;
    }

    /// <summary>The windows a shape goes on: the view and every holder up to, not including, <paramref name="top"/>; the view
    /// alone when there is no top or the walk never reaches it.</summary>
    internal static System.Collections.Generic.IReadOnlyList<IntPtr> ShapeTargets(IntPtr view, IPlatformHandle? top, Func<IntPtr, IntPtr> parentOf)
        => top != null && top.Handle != IntPtr.Zero && ChainBelow(view, top.Handle, parentOf) is { Count: > 0 } chain ? chain : new[] { view };

    private static bool Every(System.Collections.Generic.IReadOnlyList<IntPtr> windows, Func<IntPtr, bool> shape)
    {
        bool all = true;
        foreach (var w in windows) all &= shape(w);
        return all;
    }

    private static bool EnsureDisplay()
    {
        if (_noDisplay) return false;
        if (_display == IntPtr.Zero && (_display = XOpenDisplay(IntPtr.Zero)) == IntPtr.Zero) { _noDisplay = true; return false; }
        return true;
    }

    /// <summary>
    /// Put a native view above every other native view in its window (WPF CounterSheetView RaiseHwnd, :733-741: the sheet's
    /// page over the panel's browser or a video that was made after it). A native view's window sits inside holder windows the
    /// platform adds; each one from the view up to, never including, <paramref name="top"/> (the window's own handle) goes to
    /// the top of its siblings, so a later-made web view in the same window no longer draws over it. Windows: <c>SetWindowPos
    /// HWND_TOP</c> with no move, size or activation, as WPF. Linux (X11, and Wayland through XWayland): <c>XRaiseWindow</c> on
    /// each child window. Nothing is touched unless the chain reaches <paramref name="top"/>, so the app's own window is never
    /// restacked against other apps. False when nothing was raised.
    /// </summary>
    internal static bool Raise(IPlatformHandle? view, IPlatformHandle? top)
    {
        if (view == null || top == null || view.Handle == IntPtr.Zero || top.Handle == IntPtr.Zero) return false;
        try
        {
            if (OperatingSystem.IsWindows() && view.HandleDescriptor == "HWND")
            {
                if (ChainBelow(view.Handle, top.Handle, h => GetAncestor(h, GaParent)) is not { } chain) return false;
                foreach (var h in chain) SetWindowPos(h, IntPtr.Zero /* HWND_TOP */, 0, 0, 0, 0, SwpNoSize | SwpNoMove | SwpNoActivate);
                return chain.Count > 0;
            }
            if (OperatingSystem.IsLinux() && view.HandleDescriptor == "XID" && EnsureDisplay())
            {
                if (ChainBelow(view.Handle, top.Handle, X11Parent) is not { } chain) return false;
                foreach (var w in chain) XRaiseWindow(_display, w);
                XFlush(_display);
                return chain.Count > 0;
            }
        }
        catch (Exception ex) { Log.Debug("SheetRaise: failed: {E}", ex.Message); }
        return false;
    }

    /// <summary>The windows from <paramref name="start"/> up to, not including, <paramref name="top"/>; null when the walk
    /// never reaches <paramref name="top"/> (a view not in this window, or a parent the platform will not name).</summary>
    internal static System.Collections.Generic.List<IntPtr>? ChainBelow(IntPtr start, IntPtr top, Func<IntPtr, IntPtr> parentOf, int max = 16)
    {
        var chain = new System.Collections.Generic.List<IntPtr>();
        for (var h = start; h != IntPtr.Zero && chain.Count <= max; h = parentOf(h))
        {
            if (h == top) return chain;
            chain.Add(h);
        }
        return null;
    }

    private const uint GaParent = 1, SwpNoSize = 0x0001, SwpNoMove = 0x0002, SwpNoActivate = 0x0010;
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("libX11.so.6")] private static extern int XRaiseWindow(IntPtr display, IntPtr window);
    [DllImport("libX11.so.6")] private static extern int XQueryTree(IntPtr display, IntPtr window, out IntPtr root, out IntPtr parent, out IntPtr children, out uint count);
    [DllImport("libX11.so.6")] private static extern int XFree(IntPtr data);

    /// <summary>An X window's parent, or zero at the root (or when the server will not say).</summary>
    private static IntPtr X11Parent(IntPtr window)
    {
        if (XQueryTree(_display, window, out var root, out var parent, out var children, out _) == 0) return IntPtr.Zero;
        if (children != IntPtr.Zero) XFree(children);
        return parent == root ? IntPtr.Zero : parent;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XRectangle { public short X, Y; public ushort Width, Height; }

    private static bool X11ShapeRects(IntPtr window, global::Avalonia.PixelRect[] rects)
    {
        if (_noDisplay) return false;
        if (_display == IntPtr.Zero && (_display = XOpenDisplay(IntPtr.Zero)) == IntPtr.Zero) { _noDisplay = true; return false; }
        int size = Marshal.SizeOf<XRectangle>();
        var buffer = Marshal.AllocHGlobal(Math.Max(1, rects.Length) * size);
        try
        {
            for (int i = 0; i < rects.Length; i++)
            {
                var r = rects[i];
                Marshal.StructureToPtr(new XRectangle
                {
                    X = (short)Math.Clamp(r.X, short.MinValue, short.MaxValue), Y = (short)Math.Clamp(r.Y, short.MinValue, short.MaxValue),
                    Width = (ushort)Math.Clamp(r.Width, 0, ushort.MaxValue), Height = (ushort)Math.Clamp(r.Height, 0, ushort.MaxValue),
                }, buffer + i * size, false);
            }
            foreach (var kind in new[] { ShapeBounding, ShapeInput })
                XShapeCombineRectangles(_display, window, kind, 0, 0, buffer, rects.Length, ShapeSet, Unsorted);
            XFlush(_display);
            return true;
        }
        finally { Marshal.FreeHGlobal(buffer); }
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
