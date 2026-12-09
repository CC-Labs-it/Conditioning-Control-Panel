using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia.Controls;
using ConditioningControlPanel.Services.Browser;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// The X11 twin of <see cref="Win32BrowserCopyThumb"/> (WPF Services/Browser/BrowserFullscreenMirrors.cs, ccp-bugs #1639):
/// a live picture of the fullscreen browser host, drawn letterboxed into a copy window on another screen. X11 has no
/// DWM thumbnail, so this is the same idea built from the Composite and Render extensions: the host's own window is
/// redirected (automatic, so it still shows on its screen exactly as before), its off-screen picture is named
/// (<c>XCompositeNameWindowPixmap</c>, which holds the embedded WebKitGTK view too, since that is a child window), and
/// the X server scales it into a child window of the copy (<c>XRenderComposite</c> with a scale transform). The pixels
/// never leave the X server: no second player, no second sound, no display clone, no frame read back into this process.
/// <para>The child takes no input (an empty XFixes input shape), so a click still reaches the Avalonia copy window,
/// which hands focus to the host, and a double-click there still leaves fullscreen, as on Windows.</para>
/// <para>Each copy owns its own X connection and one drawing thread; disposing stops the thread, and closing the
/// connection frees the child window, the pictures and the redirect. A server without Composite 0.2 or Render, or a
/// native Wayland backend (no "XID" handle), gives no copy, as WPF does when DWM refuses a thumbnail.</para>
/// </summary>
internal sealed class X11BrowserCopyThumb : IDisposable
{
    /// <summary>The frame interval: 60 a second, the refresh a DWM thumbnail follows on a usual screen.</summary>
    internal const int FrameMs = 16;
    /// <summary>How often the source and copy sizes are read again (a fullscreen switch resizes the host after the copy opens).</summary>
    internal const int RefreshMs = 250;

    private readonly IntPtr _display, _source, _dest, _child;
    private readonly Thread _thread;
    private readonly AutoResetEvent _wake = new(false);
    private volatile bool _stop, _repoint = true;
    private IntPtr _pixmap, _sourcePicture, _childPicture, _sourceFormat, _damage;
    private int _damageEvent = -1;
    private int _srcW, _srcH, _dstW, _dstH;
    private Plan _plan;
    internal long Frames;   // read by the desk log line

    private X11BrowserCopyThumb(IntPtr display, IntPtr source, IntPtr dest, IntPtr child)
    {
        (_display, _source, _dest, _child) = (display, source, dest, child);
        _thread = new Thread(Run) { IsBackground = true, Name = "browser-copy-x11" };
    }

    /// <summary>The fitted rectangle, the source-per-destination scale in 16.16 fixed point (what an XTransform
    /// holds), and the black bars around it. Pure, so the letterbox and the transform are tested without a server.</summary>
    internal readonly record struct Plan(int Left, int Top, int Width, int Height, int ScaleX, int ScaleY, bool Scaled,
        IReadOnlyList<(int X, int Y, int W, int H)> Bars);

    internal static Plan PlanFor(int srcW, int srcH, int dstW, int dstH)
    {
        var (l, t, r, b) = BrowserFullscreenMirrorRule.FitRect(srcW, srcH, dstW, dstH);
        int w = r - l, h = b - t;
        dstW = Math.Max(1, dstW); dstH = Math.Max(1, dstH);
        int sx = srcW > 0 ? (int)Math.Round(srcW / (double)w * 65536) : 65536;
        int sy = srcH > 0 ? (int)Math.Round(srcH / (double)h * 65536) : 65536;
        var bars = new List<(int, int, int, int)>(2);
        if (l > 0) bars.Add((0, 0, l, dstH));
        if (r < dstW) bars.Add((r, 0, dstW - r, dstH));
        if (t > 0) bars.Add((l, 0, w, t));
        if (b < dstH) bars.Add((l, b, w, dstH - b));
        return new Plan(l, t, w, h, sx, sy, sx != 65536 || sy != 65536, bars);
    }

    internal static IDisposable? Open(TopLevel source, TopLevel copy)
    {
        if (!OperatingSystem.IsLinux()) return null;
        var s = source.TryGetPlatformHandle();
        var d = copy.TryGetPlatformHandle();
        if (s?.HandleDescriptor != "XID" || d?.HandleDescriptor != "XID" || s.Handle == IntPtr.Zero || d.Handle == IntPtr.Zero) return null;
        // Installs the process's non-fatal X error handler (Xlib's default one exits): a host window that closes
        // between two frames is an ignored error here, never the end of the app.
        if (!X11Overlay.IsAvailable) return null;
        IntPtr display = IntPtr.Zero;
        try
        {
            display = XOpenDisplay(IntPtr.Zero);
            if (display == IntPtr.Zero) return null;
            int major = 0, minor = 0;
            bool composite = XCompositeQueryExtension(display, out _, out _) && XCompositeQueryVersion(display, ref major, ref minor) != 0
                && (major > 0 || minor >= 2);
            bool render = XRenderQueryExtension(display, out _, out _);
            bool fixes = XFixesQueryExtension(display, out _, out _) != 0;
            if (!composite || !render || !fixes || !ReadAttrs(display, d.Handle, out var dest) || !ReadAttrs(display, s.Handle, out var src))
            {
                Log.Information("Browser fullscreen copy: X server refused (composite={C} {Maj}.{Min}, render={R}, fixes={F})",
                    composite, major, minor, render, fixes);
                XCloseDisplay(display);
                return null;
            }
            // Automatic: the server keeps showing the host where it is; the redirect only gives it a picture to name.
            XCompositeRedirectWindow(display, s.Handle, CompositeRedirectAutomatic);
            var child = XCreateSimpleWindow(display, d.Handle, 0, 0, (uint)Math.Max(1, dest.Width), (uint)Math.Max(1, dest.Height), 0, 0, 0);
            var empty = XFixesCreateRegion(display, IntPtr.Zero, 0);
            XFixesSetWindowShapeRegion(display, child, ShapeInput, 0, 0, empty);
            XFixesDestroyRegion(display, empty);
            XMapWindow(display, child);
            // Damage on the host (its embedded web view is an inferior, so a video frame counts): a notify when it
            // goes non-empty, cleared before each draw. Without the extension (or libXdamage) every frame is drawn.
            IntPtr damage = IntPtr.Zero; int damageEvent = -1;
            try
            {
                if (XDamageQueryExtension(display, out var damageBase, out _))
                {
                    damage = XDamageCreate(display, s.Handle, XDamageReportNonEmpty);
                    damageEvent = damageBase + XDamageNotify;
                }
            }
            catch (Exception) { damage = IntPtr.Zero; }
            XSync(display, false);
            Log.Information("Browser fullscreen copy: X11 composite {Maj}.{Min}, host {SW}x{SH} into {DW}x{DH}, damage {D}",
                major, minor, src.Width, src.Height, dest.Width, dest.Height, damage != IntPtr.Zero);
            var thumb = new X11BrowserCopyThumb(display, s.Handle, d.Handle, child) { _damage = damage, _damageEvent = damageEvent };
            thumb._thread.Start();
            return thumb;
        }
        catch (Exception ex)
        {
            // libXcomposite or libXrender missing: no copy, as when DWM refuses one.
            Log.Information("Browser fullscreen copy: X11 unavailable ({Type})", ex.GetType().Name);
            if (display != IntPtr.Zero) try { XCloseDisplay(display); } catch (Exception) { }
            return null;
        }
    }

    /// <summary>WPF Point: the copy or the host changed size, so the fit is worked out again on the next frame.</summary>
    internal void Point() { _repoint = true; _wake.Set(); }

    private void Run()
    {
        long nextRefresh = 0;
        var ev = Marshal.AllocHGlobal(XEventSize);
        try
        {
            while (!_stop)
            {
                long now = Environment.TickCount64;
                bool dirty = _damage == IntPtr.Zero;   // no Damage extension: every frame, as before
                if (_repoint || now >= nextRefresh) { _repoint = false; Refresh(); nextRefresh = now + RefreshMs; dirty = true; }
                // Damage: draw only when the host's picture changed, so a paused video or a still page costs nothing.
                while (XPending(_display) > 0)
                {
                    XNextEvent(_display, ev);
                    if (Marshal.ReadInt32(ev) == _damageEvent) dirty = true;
                }
                if (dirty)
                {
                    if (_damage != IntPtr.Zero) XDamageSubtract(_display, _damage, IntPtr.Zero, IntPtr.Zero);
                    Draw();
                }
                XSync(_display, false);
                _wake.WaitOne(FrameMs);
            }
        }
        catch (Exception ex) { Log.Debug("Browser fullscreen copy: X11 draw stopped ({Type})", ex.GetType().Name); }
        finally
        {
            Marshal.FreeHGlobal(ev);
            try { FreeSource(); if (_childPicture != IntPtr.Zero) XRenderFreePicture(_display, _childPicture); XCloseDisplay(_display); }
            catch (Exception ex) { Log.Debug("Browser fullscreen copy: X11 close ({Type})", ex.GetType().Name); }
        }
    }

    private void Refresh()
    {
        // The host's picture is named again each time: a resize or a remap gives the window new storage, and an old
        // name would show a frozen frame.
        FreeSource();
        if (!ReadAttrs(_display, _source, out var src) || src.MapState != IsViewable || src.Width <= 0 || src.Height <= 0) return;
        if (_sourceFormat == IntPtr.Zero) _sourceFormat = XRenderFindVisualFormat(_display, src.Visual);
        if (_sourceFormat == IntPtr.Zero) return;
        _pixmap = XCompositeNameWindowPixmap(_display, _source);
        if (_pixmap == IntPtr.Zero) return;
        _sourcePicture = XRenderCreatePicture(_display, _pixmap, _sourceFormat, 0, IntPtr.Zero);
        if (ReadAttrs(_display, _dest, out var dest) && (dest.Width != _dstW || dest.Height != _dstH) && dest.Width > 0 && dest.Height > 0)
        {
            XMoveResizeWindow(_display, _child, 0, 0, (uint)dest.Width, (uint)dest.Height);
            (_dstW, _dstH) = (dest.Width, dest.Height);
        }
        if (_childPicture == IntPtr.Zero && ReadAttrs(_display, _child, out var child))
        {
            var format = XRenderFindVisualFormat(_display, child.Visual);
            if (format != IntPtr.Zero) _childPicture = XRenderCreatePicture(_display, _child, format, 0, IntPtr.Zero);
        }
        (_srcW, _srcH) = (src.Width, src.Height);
        _plan = PlanFor(_srcW, _srcH, _dstW, _dstH);
        var transform = new XTransform
        {
            M00 = _plan.ScaleX, M11 = _plan.ScaleY, M22 = 65536,
        };
        XRenderSetPictureTransform(_display, _sourcePicture, ref transform);
        XRenderSetPictureFilter(_display, _sourcePicture, _plan.Scaled ? "bilinear" : "nearest", IntPtr.Zero, 0);
    }

    private void Draw()
    {
        if (_sourcePicture == IntPtr.Zero || _childPicture == IntPtr.Zero || _dstW <= 0) return;
        var black = new XRenderColor { Alpha = 0xffff };
        foreach (var (x, y, w, h) in _plan.Bars) XRenderFillRectangle(_display, PictOpSrc, _childPicture, ref black, x, y, (uint)w, (uint)h);
        XRenderComposite(_display, PictOpSrc, _sourcePicture, IntPtr.Zero, _childPicture, 0, 0, 0, 0,
            _plan.Left, _plan.Top, (uint)_plan.Width, (uint)_plan.Height);
        Frames++;
    }

    private void FreeSource()
    {
        if (_sourcePicture != IntPtr.Zero) XRenderFreePicture(_display, _sourcePicture);
        if (_pixmap != IntPtr.Zero) XFreePixmap(_display, _pixmap);
        _sourcePicture = _pixmap = IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_stop) return;
        _stop = true;
        _wake.Set();
        if (Thread.CurrentThread != _thread) _thread.Join(1000);
        Log.Information("Browser fullscreen copy: X11 copy closed after {Frames} frames", Frames);
    }

    private readonly record struct Attrs(int Width, int Height, int MapState, IntPtr Visual);

    private static bool ReadAttrs(IntPtr display, IntPtr window, out Attrs attrs)
    {
        attrs = default;
        var p = Marshal.AllocHGlobal(XWindowAttributesSize);
        try
        {
            if (XGetWindowAttributes(display, window, p) == 0) return false;
            attrs = new Attrs(Marshal.ReadInt32(p, OffWidth), Marshal.ReadInt32(p, OffHeight), Marshal.ReadInt32(p, OffMapState),
                Marshal.ReadIntPtr(p, OffVisual));
            return true;
        }
        finally { Marshal.FreeHGlobal(p); }
    }

    // Values from the system headers (X.h, composite.h, render.h, shapeconst.h) and sizeof/offsetof on x86_64.
    private const int CompositeRedirectAutomatic = 0, PictOpSrc = 1, ShapeInput = 2, IsViewable = 2;
    private const int XDamageReportNonEmpty = 3, XDamageNotify = 0, XEventSize = 192;
    private const int XWindowAttributesSize = 136, OffWidth = 8, OffHeight = 12, OffVisual = 24, OffMapState = 92;

    [StructLayout(LayoutKind.Sequential)] private struct XRenderColor { public ushort Red, Green, Blue, Alpha; }
    [StructLayout(LayoutKind.Sequential)]
    private struct XTransform { public int M00, M01, M02, M10, M11, M12, M20, M21, M22; }

    private const string LibX11 = "libX11.so.6", LibXcomposite = "libXcomposite.so.1", LibXrender = "libXrender.so.1",
        LibXfixes = "libXfixes.so.3", LibXdamage = "libXdamage.so.1";
    [DllImport(LibX11)] private static extern int XPending(IntPtr display);
    [DllImport(LibX11)] private static extern int XNextEvent(IntPtr display, IntPtr eventReturn);
    [DllImport(LibXdamage)] private static extern bool XDamageQueryExtension(IntPtr display, out int eventBase, out int errorBase);
    [DllImport(LibXdamage)] private static extern IntPtr XDamageCreate(IntPtr display, IntPtr drawable, int level);
    [DllImport(LibXdamage)] private static extern void XDamageSubtract(IntPtr display, IntPtr damage, IntPtr repair, IntPtr parts);
    [DllImport(LibX11)] private static extern IntPtr XOpenDisplay(IntPtr name);
    [DllImport(LibX11)] private static extern int XCloseDisplay(IntPtr display);
    [DllImport(LibX11)] private static extern int XSync(IntPtr display, bool discard);
    [DllImport(LibX11)] private static extern int XGetWindowAttributes(IntPtr display, IntPtr window, IntPtr attributes);
    [DllImport(LibX11)] private static extern IntPtr XCreateSimpleWindow(IntPtr display, IntPtr parent, int x, int y, uint width, uint height,
        uint borderWidth, nuint border, nuint background);
    [DllImport(LibX11)] private static extern int XMapWindow(IntPtr display, IntPtr window);
    [DllImport(LibX11)] private static extern int XMoveResizeWindow(IntPtr display, IntPtr window, int x, int y, uint width, uint height);
    [DllImport(LibX11)] private static extern int XFreePixmap(IntPtr display, IntPtr pixmap);
    [DllImport(LibXcomposite)] private static extern bool XCompositeQueryExtension(IntPtr display, out int eventBase, out int errorBase);
    [DllImport(LibXcomposite)] private static extern int XCompositeQueryVersion(IntPtr display, ref int major, ref int minor);
    [DllImport(LibXcomposite)] private static extern void XCompositeRedirectWindow(IntPtr display, IntPtr window, int update);
    [DllImport(LibXcomposite)] private static extern IntPtr XCompositeNameWindowPixmap(IntPtr display, IntPtr window);
    [DllImport(LibXrender)] private static extern bool XRenderQueryExtension(IntPtr display, out int eventBase, out int errorBase);
    [DllImport(LibXrender)] private static extern IntPtr XRenderFindVisualFormat(IntPtr display, IntPtr visual);
    [DllImport(LibXrender)] private static extern IntPtr XRenderCreatePicture(IntPtr display, IntPtr drawable, IntPtr format, nuint valueMask, IntPtr attributes);
    [DllImport(LibXrender)] private static extern void XRenderFreePicture(IntPtr display, IntPtr picture);
    [DllImport(LibXrender)] private static extern void XRenderSetPictureTransform(IntPtr display, IntPtr picture, ref XTransform transform);
    [DllImport(LibXrender)] private static extern void XRenderSetPictureFilter(IntPtr display, IntPtr picture, string filter, IntPtr parameters, int count);
    [DllImport(LibXrender)] private static extern void XRenderComposite(IntPtr display, int op, IntPtr src, IntPtr mask, IntPtr dst,
        int srcX, int srcY, int maskX, int maskY, int dstX, int dstY, uint width, uint height);
    [DllImport(LibXrender)] private static extern void XRenderFillRectangle(IntPtr display, int op, IntPtr dst, ref XRenderColor color,
        int x, int y, uint width, uint height);
    [DllImport(LibXfixes)] private static extern int XFixesQueryExtension(IntPtr display, out int eventBase, out int errorBase);
    [DllImport(LibXfixes)] private static extern IntPtr XFixesCreateRegion(IntPtr display, IntPtr rectangles, int count);
    [DllImport(LibXfixes)] private static extern void XFixesSetWindowShapeRegion(IntPtr display, IntPtr window, int shapeKind, int xOffset, int yOffset, IntPtr region);
    [DllImport(LibXfixes)] private static extern void XFixesDestroyRegion(IntPtr display, IntPtr region);
}
