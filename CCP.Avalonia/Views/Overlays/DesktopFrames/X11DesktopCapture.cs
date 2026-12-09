using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

/// <summary>
/// Brain Drain's desktop frames on X11 (WPF <c>BrainDrainCapturePump</c>'s GDI shrink, rebuilt from X requests):
/// the monitor shrunk to 1/downscale, WITHOUT this app's overlay windows, so the blur never feeds on itself.
///
/// <para><b>How.</b> Every top-level window is redirected off screen (Composite: <c>RedirectSubwindows</c> in
/// Automatic mode on the root, which coexists with a compositing manager's Manual redirect and makes the server
/// keep each window's picture in a pixmap when no compositor runs). The frame is then composed on the server
/// with Render, bottom to top in the server's own stacking order (<c>QueryTree</c> on the root, which holds the
/// window manager frames AND override-redirect windows that <c>_NET_CLIENT_LIST_STACKING</c> leaves out): the
/// wallpaper pixmap first (<c>_XROOTPMAP_ID</c>), then each viewable window through a picture on the window with a
/// downscale transform and a box filter (the GDI HALFTONE shrink), skipping our own overlays. Only the small
/// frame crosses the socket (<c>GetImage</c> of a 480x270 pixmap for a 1080p monitor).</para>
///
/// <para><b>Ours.</b> A root child belongs to this process when its client's <c>_NET_WM_PID</c> is our pid; it is
/// left out when it is an overlay (<see cref="DesktopFrameRules.LeaveOut"/>): override-redirect, keep-above, or
/// WM_CLASS <c>ccp-overlay</c>. The panel window itself stays in the picture, as it does in the WPF capture.</para>
///
/// <para><b>Threads.</b> One Xlib connection of its own, used under <see cref="_gate"/> by whichever pump thread
/// asks; it closes itself after two idle seconds, which also drops the redirect (Composite redirects belong to
/// the client). Errors go to the process handler that <c>X11Overlay</c> installs (non-fatal).</para>
///
/// <para><b>Where it cannot see.</b> Under a Wayland session this connection is XWayland, which holds only X
/// clients and an empty root, so <see cref="DesktopFrames"/> never picks it there.</para>
/// </summary>
internal sealed class X11DesktopCapture : IDisposable
{
    private const string LibX11 = "libX11.so.6";
    private const string LibXcomposite = "libXcomposite.so.1";
    private const string LibXrender = "libXrender.so.1";
    private const string LibXfixes = "libXfixes.so.3";

    private readonly object _gate = new();
    private IntPtr _d;
    private IntPtr _root;
    private int _rootDepth;
    private IntPtr _rootVisual;
    private bool _broken;
    private long _lastUse;
    private Timer? _idle;
    private readonly int _selfPid = Environment.ProcessId;
    private IntPtr _atomPid, _atomState, _atomAbove, _atomRootPmap, _atomEsetroot, _atomWmClass;
    private readonly Dictionary<IntPtr, Known> _known = new();
    private IntPtr _dstPixmap, _dstPicture;
    private int _dstW, _dstH;

    /// <summary>Per root child: whether to leave it out, its Render picture (null until first composed).</summary>
    private sealed class Known
    {
        public bool Resolved;
        public int Tries;
        public bool Own;
        public IntPtr Client;
        public IntPtr Picture;
        public int Downscale;
        public bool Seen;
    }

    /// <summary>Extra windows of ours to leave out by id (the drain hosts, registered by <see cref="DesktopFrames.Adopt"/>).</summary>
    internal static Func<IntPtr, bool> ExtraLeaveOut = _ => false;

    /// <summary>Why the last capture produced nothing (logs and tests).</summary>
    internal string? LastFailure { get; private set; }

    /// <summary>Windows composed into the last frame and windows of ours left out of it.</summary>
    internal int LastComposed { get; private set; }
    internal int LastLeftOut { get; private set; }

    /// <summary>The colour under every window where no wallpaper pixmap exists (opaque BGRA as 0xAARRGGBB).</summary>
    internal uint Backdrop { get; set; } = 0xFF000000;

    /// <summary>
    /// One small opaque BGRA frame of the monitor at (<paramref name="x"/>, <paramref name="y"/>) sized
    /// <paramref name="width"/> x <paramref name="height"/> device pixels, shrunk to 1/<paramref name="downscale"/>
    /// (even sizes, as WPF CreateSlot), written into <paramref name="pixels"/> (row stride = 4 x small width).
    /// False when X cannot give one (no display, no Composite/Render, a server error).
    /// </summary>
    internal bool Capture(int x, int y, int width, int height, int downscale, byte[] pixels, out int smallWidth, out int smallHeight)
    {
        (smallWidth, smallHeight) = DesktopFrameRules.SmallSize(width, height, downscale);
        if (width <= 0 || height <= 0 || pixels.Length < smallWidth * smallHeight * 4) { LastFailure = "bad size"; return false; }
        lock (_gate)
        {
            _lastUse = Environment.TickCount64;
            if (!Open()) return false;
            try { return Compose(x, y, width, height, Math.Max(1, downscale), pixels, smallWidth, smallHeight); }
            catch (Exception ex) { LastFailure = ex.Message; CloseLocked(); return false; }
        }
    }

    private bool Open()
    {
        if (_d != IntPtr.Zero) return true;
        if (_broken) return false;
        try
        {
            // The process error handler (X11Overlay's, non-fatal) must exist before this connection can err.
            _ = ConditioningControlPanel.Avalonia.Platform.X11Overlay.IsAvailable;
            _d = XOpenDisplay(IntPtr.Zero);
            if (_d == IntPtr.Zero) { LastFailure = "no X display"; _broken = true; return false; }
            if (!XCompositeQueryExtension(_d, out _, out _) || XCompositeQueryVersion(_d, out int maj, out int min) == 0
                || maj == 0 && min < 2)
            { LastFailure = "no Composite 0.2"; CloseLocked(); _broken = true; return false; }
            if (!XRenderQueryExtension(_d, out _, out _)) { LastFailure = "no Render"; CloseLocked(); _broken = true; return false; }
            // Extensions are negotiated per connection (X11Overlay's note): XFixes reads the windows' shapes.
            if (!XFixesQueryExtension(_d, out _, out _)) { LastFailure = "no XFixes"; CloseLocked(); _broken = true; return false; }
            int screen = XDefaultScreen(_d);
            _root = XRootWindow(_d, screen);
            _rootDepth = XDefaultDepth(_d, screen);
            _rootVisual = XDefaultVisual(_d, screen);
            _atomPid = XInternAtom(_d, "_NET_WM_PID", false);
            _atomState = XInternAtom(_d, "_NET_WM_STATE", false);
            _atomAbove = XInternAtom(_d, "_NET_WM_STATE_ABOVE", false);
            _atomRootPmap = XInternAtom(_d, "_XROOTPMAP_ID", false);
            _atomEsetroot = XInternAtom(_d, "ESETROOT_PMAP_ID", false);
            _atomWmClass = (IntPtr)67; // XA_WM_CLASS
            // Automatic: the server keeps drawing the screen itself; with a compositing manager this only adds our
            // claim beside its Manual one. Either way every top-level now has a pixmap a picture can read.
            XCompositeRedirectSubwindows(_d, _root, 0 /* CompositeRedirectAutomatic */);
            XSync(_d, false);
            _idle ??= new Timer(_ => IdleCheck(), null, 2000, 2000);
            return true;
        }
        catch (DllNotFoundException ex) { LastFailure = ex.Message; _broken = true; _d = IntPtr.Zero; return false; }
        catch (EntryPointNotFoundException ex) { LastFailure = ex.Message; _broken = true; _d = IntPtr.Zero; return false; }
    }

    private void IdleCheck()
    {
        lock (_gate)
        {
            if (_d != IntPtr.Zero && Environment.TickCount64 - _lastUse > 2000) CloseLocked();
        }
    }

    private bool Compose(int mx, int my, int mw, int mh, int ds, byte[] pixels, int sw, int sh)
    {
        EnsureTarget(sw, sh);
        // 1. The wallpaper (or the backdrop colour), shrunk the same way.
        var color = ToRenderColor(Backdrop);
        XRenderFillRectangle(_d, 1 /* PictOpSrc */, _dstPicture, ref color, 0, 0, (uint)sw, (uint)sh);
        IntPtr wallpaper = ReadPixmapProperty(_root, _atomRootPmap);
        if (wallpaper == IntPtr.Zero) wallpaper = ReadPixmapProperty(_root, _atomEsetroot);
        if (wallpaper != IntPtr.Zero)
        {
            var fmt = XRenderFindVisualFormat(_d, _rootVisual);
            if (fmt != IntPtr.Zero)
            {
                var pic = XRenderCreatePicture(_d, wallpaper, fmt, 0, IntPtr.Zero);
                SetShrink(pic, ds);
                SetPlace(pic, ds, -mx, -my);
                XRenderComposite(_d, 1 /* Src */, pic, IntPtr.Zero, _dstPicture, 0, 0, 0, 0, 0, 0, (uint)sw, (uint)sh);
                XRenderFreePicture(_d, pic);
            }
        }

        // 2. Every viewable top-level, bottom to top, ours left out.
        int composed = 0, leftOut = 0;
        foreach (var k in _known.Values) k.Seen = false;
        var children = QueryChildren(_root);
        var attrs = Marshal.AllocHGlobal(XWindowAttributesSize);
        try
        {
            foreach (var w in children)
            {
                if (!_known.TryGetValue(w, out var known)) _known[w] = known = new Known();
                known.Seen = true;
                if (XGetWindowAttributes(_d, w, attrs) == 0) continue;
                int wx = Marshal.ReadInt32(attrs, 0), wy = Marshal.ReadInt32(attrs, 4);
                int ww = Marshal.ReadInt32(attrs, 8), wh = Marshal.ReadInt32(attrs, 12), bw = Marshal.ReadInt32(attrs, 16);
                IntPtr visual = Marshal.ReadIntPtr(attrs, 24);
                int cls = Marshal.ReadInt32(attrs, 40), mapState = Marshal.ReadInt32(attrs, 92);
                bool overrideRedirect = Marshal.ReadInt32(attrs, 120) != 0;
                if (cls != 1 /* InputOutput */ || mapState != 2 /* IsViewable */) continue;
                int ox = wx - mx, oy = wy - my, ow = ww + 2 * bw, oh = wh + 2 * bw;
                if (!DesktopFrameRules.Intersects(ox, oy, ow, oh, mw, mh)) continue;
                if (!known.Resolved) Resolve(w, known);
                if (known.Own && (ExtraLeaveOut(known.Client) || ExtraLeaveOut(w)
                    || DesktopFrameRules.LeaveOut(true, overrideRedirect, IsAbove(known.Client), ReadClass(known.Client))))
                { leftOut++; continue; }
                if (known.Picture == IntPtr.Zero)
                {
                    var fmt = XRenderFindVisualFormat(_d, visual);
                    if (fmt == IntPtr.Zero) continue;
                    var pa = Marshal.AllocHGlobal(PictureAttributesSize);
                    try
                    {
                        for (int i = 0; i < PictureAttributesSize; i += 4) Marshal.WriteInt32(pa, i, 0);
                        Marshal.WriteInt32(pa, 44, 1); // subwindow_mode = IncludeInferiors: the frame with its client
                        known.Picture = XRenderCreatePicture(_d, w, fmt, 1 << 8 /* CPSubwindowMode */, pa);
                    }
                    finally { Marshal.FreeHGlobal(pa); }
                    known.Downscale = 0;
                }
                if (known.Downscale != ds) { SetShrink(known.Picture, ds); known.Downscale = ds; }
                // The picture's origin is inside the border; the frame maps small pixel p to ds*p - origin.
                SetPlace(known.Picture, ds, -(ox + bw), -(oy + bw));
                var r = DesktopFrameRules.SmallRect(ox, oy, ow, oh, ds, sw, sh);
                if (r.Width <= 0 || r.Height <= 0) continue;
                // A shaped window (xeyes, a rounded frame) draws only inside its bounding shape: its pixmap holds
                // stale pixels outside it, which a compositor also clips away.
                bool clipped = ClipToShape(w, ox + bw, oy + bw, ww, wh, ds, sw, sh);
                XRenderComposite(_d, 3 /* PictOpOver */, known.Picture, IntPtr.Zero, _dstPicture,
                    r.X, r.Y, 0, 0, r.X, r.Y, (uint)r.Width, (uint)r.Height);
                if (clipped) XFixesSetPictureClipRegion(_d, _dstPicture, 0, 0, IntPtr.Zero);
                composed++;
            }
        }
        finally { Marshal.FreeHGlobal(attrs); }

        // Windows gone since the last frame: drop their pictures (the server already freed a destroyed one's;
        // the free then errs harmlessly).
        List<IntPtr>? gone = null;
        foreach (var (id, k) in _known) if (!k.Seen) (gone ??= new()).Add(id);
        if (gone != null)
            foreach (var id in gone)
            {
                if (_known[id].Picture != IntPtr.Zero) XRenderFreePicture(_d, _known[id].Picture);
                _known.Remove(id);
            }

        // 3. The small frame back to us (Z format, 32 bits a pixel: BGRX on a little-endian server).
        var image = XGetImage(_d, _dstPixmap, 0, 0, (uint)sw, (uint)sh, ~0UL, 2 /* ZPixmap */);
        if (image == IntPtr.Zero) { LastFailure = "GetImage refused"; return false; }
        try
        {
            int bpp = Marshal.ReadInt32(image, 48), stride = Marshal.ReadInt32(image, 44);
            IntPtr data = Marshal.ReadIntPtr(image, 16);
            if (bpp != 32 || data == IntPtr.Zero) { LastFailure = $"image bpp {bpp}"; return false; }
            for (int row = 0; row < sh; row++) Marshal.Copy(data + row * stride, pixels, row * sw * 4, sw * 4);
            for (int i = 3; i < sw * sh * 4; i += 4) pixels[i] = 255; // the pad byte is undefined: frames are opaque
        }
        finally { XDestroyImage(image); }
        LastComposed = composed; LastLeftOut = leftOut; LastFailure = null;
        return true;
    }

    /// <summary>Clip the frame to a shaped window's bounding shape, shrunk; false (no clip set) for a plain rectangle.</summary>
    private bool ClipToShape(IntPtr w, int x, int y, int width, int height, int ds, int sw, int sh)
    {
        var region = XFixesCreateRegionFromWindow(_d, w, 0 /* ShapeBounding */);
        if (region == IntPtr.Zero) return false;
        IntPtr rects = IntPtr.Zero;
        try
        {
            rects = XFixesFetchRegion(_d, region, out int n);
            if (rects == IntPtr.Zero || n <= 0) return false;
            var shape = new (int X, int Y, int W, int H)[n];
            for (int i = 0; i < n; i++)
                shape[i] = (Marshal.ReadInt16(rects, i * 8), Marshal.ReadInt16(rects, i * 8 + 2),
                    (ushort)Marshal.ReadInt16(rects, i * 8 + 4), (ushort)Marshal.ReadInt16(rects, i * 8 + 6));
            if (DesktopFrameRules.IsWholeWindow(shape, width, height)) return false;
            var small = DesktopFrameRules.ShrinkShape(shape, x, y, ds, sw, sh);
            var packed = new short[small.Length * 4];
            for (int i = 0; i < small.Length; i++)
            {
                packed[i * 4] = (short)small[i].X; packed[i * 4 + 1] = (short)small[i].Y;
                packed[i * 4 + 2] = (short)small[i].W; packed[i * 4 + 3] = (short)small[i].H;
            }
            XRenderSetPictureClipRectangles(_d, _dstPicture, 0, 0, packed, small.Length);
            return true;
        }
        finally
        {
            if (rects != IntPtr.Zero) XFree(rects);
            XFixesDestroyRegion(_d, region);
        }
    }

    /// <summary>Find the client under a root child (the window manager's frame holds it one or two levels down)
    /// and whether it is ours. A window whose client has not been reparented in yet is asked again later.</summary>
    private void Resolve(IntPtr top, Known known)
    {
        var client = FindClient(top, 0);
        known.Client = client != IntPtr.Zero ? client : top;
        int pid = ReadCardinal(known.Client, _atomPid);
        if (pid != 0 || ++known.Tries >= 15 || client != IntPtr.Zero && client != top) known.Resolved = true;
        known.Own = pid == _selfPid;
    }

    private IntPtr FindClient(IntPtr w, int depth)
    {
        if (ReadCardinal(w, _atomPid) != 0) return w;
        if (depth >= 3) return IntPtr.Zero;
        foreach (var c in QueryChildren(w))
        {
            var found = FindClient(c, depth + 1);
            if (found != IntPtr.Zero) return found;
        }
        return IntPtr.Zero;
    }

    private bool IsAbove(IntPtr client)
    {
        if (XGetWindowProperty(_d, client, _atomState, IntPtr.Zero, (IntPtr)64, false, (IntPtr)4 /* XA_ATOM */,
                out _, out int format, out ulong count, out _, out var data) != 0 || data == IntPtr.Zero) return false;
        try
        {
            if (format != 32) return false;
            for (ulong i = 0; i < count; i++) if (Marshal.ReadIntPtr(data, (int)i * IntPtr.Size) == _atomAbove) return true;
            return false;
        }
        finally { XFree(data); }
    }

    private string? ReadClass(IntPtr client)
    {
        if (XGetWindowProperty(_d, client, _atomWmClass, IntPtr.Zero, (IntPtr)64, false, (IntPtr)31 /* XA_STRING */,
                out _, out int format, out ulong count, out _, out var data) != 0 || data == IntPtr.Zero) return null;
        try { return format == 8 && count > 0 ? Marshal.PtrToStringAnsi(data) : null; }
        finally { XFree(data); }
    }

    private int ReadCardinal(IntPtr w, IntPtr atom)
    {
        if (XGetWindowProperty(_d, w, atom, IntPtr.Zero, (IntPtr)1, false, (IntPtr)6 /* XA_CARDINAL */,
                out _, out int format, out ulong count, out _, out var data) != 0 || data == IntPtr.Zero) return 0;
        try { return format == 32 && count > 0 ? (int)Marshal.ReadIntPtr(data) : 0; }
        finally { XFree(data); }
    }

    private IntPtr ReadPixmapProperty(IntPtr w, IntPtr atom)
    {
        if (XGetWindowProperty(_d, w, atom, IntPtr.Zero, (IntPtr)1, false, (IntPtr)20 /* XA_PIXMAP */,
                out _, out int format, out ulong count, out _, out var data) != 0 || data == IntPtr.Zero) return IntPtr.Zero;
        try { return format == 32 && count > 0 ? Marshal.ReadIntPtr(data) : IntPtr.Zero; }
        finally { XFree(data); }
    }

    private List<IntPtr> QueryChildren(IntPtr w)
    {
        var result = new List<IntPtr>();
        if (XQueryTree(_d, w, out _, out _, out var children, out uint count) == 0) return result;
        try { for (int i = 0; i < count; i++) result.Add(Marshal.ReadIntPtr(children, i * IntPtr.Size)); }
        finally { if (children != IntPtr.Zero) XFree(children); }
        return result;
    }

    private void EnsureTarget(int w, int h)
    {
        if (_dstPixmap != IntPtr.Zero && _dstW == w && _dstH == h) return;
        if (_dstPicture != IntPtr.Zero) XRenderFreePicture(_d, _dstPicture);
        if (_dstPixmap != IntPtr.Zero) XFreePixmap(_d, _dstPixmap);
        _dstPixmap = XCreatePixmap(_d, _root, (uint)w, (uint)h, 24);
        _dstPicture = XRenderCreatePicture(_d, _dstPixmap, XRenderFindStandardFormat(_d, 1 /* PictStandardRGB24 */), 0, IntPtr.Zero);
        _dstW = w; _dstH = h;
    }

    /// <summary>The box filter that averages each ds x ds block (WPF's HALFTONE shrink); bilinear where a server
    /// has no convolution filter.</summary>
    private void SetShrink(IntPtr picture, int ds)
    {
        var p = DesktopFrameRules.BoxKernel(ds);
        XRenderSetPictureFilter(_d, picture, "convolution", p, p.Length);
    }

    private void SetPlace(IntPtr picture, int ds, int tx, int ty)
    {
        var m = DesktopFrameRules.ShrinkTransform(ds, tx, ty);
        XRenderSetPictureTransform(_d, picture, m);
    }

    private static XRenderColor ToRenderColor(uint argb) => new()
    {
        Red = (ushort)(((argb >> 16) & 0xFF) * 257),
        Green = (ushort)(((argb >> 8) & 0xFF) * 257),
        Blue = (ushort)((argb & 0xFF) * 257),
        Alpha = 0xFFFF,
    };

    private void CloseLocked()
    {
        if (_d == IntPtr.Zero) return;
        try { XCloseDisplay(_d); } catch { }   // frees every picture and pixmap and ends our redirect
        _d = IntPtr.Zero; _dstPixmap = _dstPicture = IntPtr.Zero; _dstW = _dstH = 0;
        _known.Clear();
    }

    public void Dispose()
    {
        lock (_gate) { CloseLocked(); _idle?.Dispose(); _idle = null; }
    }

    // ---- interop (LP64 layouts, from the Xlib and Xrender headers) ----
    private const int XWindowAttributesSize = 136;
    private const int PictureAttributesSize = 72;

    [StructLayout(LayoutKind.Sequential)]
    private struct XRenderColor { public ushort Red, Green, Blue, Alpha; }

    [DllImport(LibX11)] private static extern IntPtr XOpenDisplay(IntPtr name);
    [DllImport(LibX11)] private static extern int XCloseDisplay(IntPtr d);
    [DllImport(LibX11)] private static extern int XSync(IntPtr d, bool discard);
    [DllImport(LibX11)] private static extern int XDefaultScreen(IntPtr d);
    [DllImport(LibX11)] private static extern IntPtr XRootWindow(IntPtr d, int screen);
    [DllImport(LibX11)] private static extern int XDefaultDepth(IntPtr d, int screen);
    [DllImport(LibX11)] private static extern IntPtr XDefaultVisual(IntPtr d, int screen);
    [DllImport(LibX11)] private static extern IntPtr XInternAtom(IntPtr d, string name, bool onlyIfExists);
    [DllImport(LibX11)] private static extern int XQueryTree(IntPtr d, IntPtr w, out IntPtr root, out IntPtr parent, out IntPtr children, out uint count);
    [DllImport(LibX11)] private static extern int XGetWindowAttributes(IntPtr d, IntPtr w, IntPtr attributes);
    [DllImport(LibX11)] private static extern int XGetWindowProperty(IntPtr d, IntPtr w, IntPtr property, IntPtr offset, IntPtr length,
        bool delete, IntPtr reqType, out IntPtr actualType, out int actualFormat, out ulong count, out ulong after, out IntPtr data);
    [DllImport(LibX11)] private static extern int XFree(IntPtr data);
    [DllImport(LibX11)] private static extern IntPtr XCreatePixmap(IntPtr d, IntPtr drawable, uint width, uint height, uint depth);
    [DllImport(LibX11)] private static extern int XFreePixmap(IntPtr d, IntPtr pixmap);
    [DllImport(LibX11)] private static extern IntPtr XGetImage(IntPtr d, IntPtr drawable, int x, int y, uint width, uint height, ulong planes, int format);
    [DllImport(LibX11)] private static extern int XDestroyImage(IntPtr image);
    [DllImport(LibXcomposite)] private static extern bool XCompositeQueryExtension(IntPtr d, out int eventBase, out int errorBase);
    [DllImport(LibXcomposite)] private static extern int XCompositeQueryVersion(IntPtr d, out int major, out int minor);
    [DllImport(LibXcomposite)] private static extern void XCompositeRedirectSubwindows(IntPtr d, IntPtr window, int update);
    [DllImport(LibXrender)] private static extern bool XRenderQueryExtension(IntPtr d, out int eventBase, out int errorBase);
    [DllImport(LibXrender)] private static extern IntPtr XRenderFindVisualFormat(IntPtr d, IntPtr visual);
    [DllImport(LibXrender)] private static extern IntPtr XRenderFindStandardFormat(IntPtr d, int format);
    [DllImport(LibXrender)] private static extern IntPtr XRenderCreatePicture(IntPtr d, IntPtr drawable, IntPtr format, ulong mask, IntPtr attributes);
    [DllImport(LibXrender)] private static extern void XRenderFreePicture(IntPtr d, IntPtr picture);
    [DllImport(LibXrender)] private static extern void XRenderSetPictureTransform(IntPtr d, IntPtr picture, int[] transform);
    [DllImport(LibXrender)] private static extern void XRenderSetPictureFilter(IntPtr d, IntPtr picture, string filter, int[] values, int count);
    [DllImport(LibXrender)] private static extern void XRenderComposite(IntPtr d, int op, IntPtr src, IntPtr mask, IntPtr dst,
        int srcX, int srcY, int maskX, int maskY, int dstX, int dstY, uint width, uint height);
    [DllImport(LibXrender)] private static extern void XRenderSetPictureClipRectangles(IntPtr d, IntPtr picture, int x, int y, short[] rects, int count);
    [DllImport(LibXfixes)] private static extern bool XFixesQueryExtension(IntPtr d, out int eventBase, out int errorBase);
    [DllImport(LibXfixes)] private static extern IntPtr XFixesCreateRegionFromWindow(IntPtr d, IntPtr window, int kind);
    [DllImport(LibXfixes)] private static extern IntPtr XFixesFetchRegion(IntPtr d, IntPtr region, out int count);
    [DllImport(LibXfixes)] private static extern void XFixesDestroyRegion(IntPtr d, IntPtr region);
    [DllImport(LibXfixes)] private static extern void XFixesSetPictureClipRegion(IntPtr d, IntPtr picture, int x, int y, IntPtr region);
    [DllImport(LibXrender)] private static extern void XRenderFillRectangle(IntPtr d, int op, IntPtr dst, ref XRenderColor color, int x, int y, uint width, uint height);
}
