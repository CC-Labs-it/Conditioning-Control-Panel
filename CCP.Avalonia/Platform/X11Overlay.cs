using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Services;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// The two window behaviours the Chaos overlays need that Avalonia does not expose: making a
/// visible window transparent to the mouse, and pinning one overlay directly above another.
///
/// <para><b>Why this is a shim and not a port.</b> On Windows these are
/// <c>WS_EX_TRANSPARENT</c> (39 files) and <c>SetWindowPos(HWND_TOPMOST)</c> (34 files), each
/// P/Invoked at the call site. Both have exact X11 equivalents, so the overlays keep behaving
/// as they do today rather than losing a feature — but Avalonia.X11 12.1.1 binds neither, which
/// was verified by extracting the assembly's symbols rather than assumed.</para>
///
/// <para>Avalonia maps <c>Window.Topmost</c> to <c>_NET_WM_STATE_ABOVE</c>. Managed windows
/// use <see cref="RaiseManaged"/> to reassert their order without focus. The case that state
/// does NOT cover — sitting above ANOTHER app's focused fullscreen window, which KWin promotes
/// above the keep-above layer — is what <see cref="SetOverrideRedirect"/> is for: an
/// override-redirect window is never managed by the WM at all, so no WM layer policy applies.</para>
///
/// <para><b>Windows goes through the same entry points.</b> A window whose platform handle is an
/// "HWND" is routed to <see cref="Win32Overlay"/> (<see cref="BackendOf"/>), so no call site
/// branches on the OS. <c>RestackAbove</c> uses the sibling's Win32 predecessor to insert above it.</para>
///
/// <para><b>Everything in here fails silently if written carelessly</b>, which is why each guard
/// below is explicit rather than defensive habit:</para>
/// <list type="bullet">
///   <item>X extensions are negotiated PER CONNECTION. Without <c>XFixesQueryExtension</c> on
///         this class's own display, the shape requests are dropped by the server with no error
///         and the window simply stays clickable.</item>
///   <item>This class owns its display, so nothing else ever flushes it. Unflushed requests sit
///         in the buffer indefinitely and the toggle appears to do nothing.</item>
///   <item>Xlib's default error handler calls <c>exit()</c>. The overlays create and destroy
///         windows constantly, so an XID that dies between the handle read and the call here
///         would take the whole app down. The handler below logs and continues.</item>
///   <item>Xlib is not thread-safe and the display is shared, so every entry point locks.</item>
/// </list>
/// </summary>
internal enum OverlayBackend { None, X11, Win32 }

internal static class X11Overlay
{
    // Values read from the system headers, not from memory - a wrong constant here compiles and
    // then silently addresses the wrong thing.
    private const int ShapeInput = 2;        // X11/extensions/shapeconst.h
    private const int ClientMessage = 33;    // X11/X.h
    private const int Below = 1;
    private const int Above = 0;             // X11/X.h
    private const long SubstructureMask = 1572864;  // SubstructureRedirect|SubstructureNotify
    private const long SourcePager = 2;      // netwm_def.h RequestSource::FromTool
    private const int XEventSize = 192;      // sizeof(XEvent), from the compiler
    private const int XSetWindowAttributesSize = 112;  // sizeof(XSetWindowAttributes), from the compiler
    private const int XWindowAttributesSize = 136;     // sizeof(XWindowAttributes), from the compiler
    private const int OffMapState = 92;                // offsetof(XWindowAttributes, map_state) on LP64
    private const int OffOverrideRedirect = 120;       // offsetof(XWindowAttributes, override_redirect) on LP64
    private const nuint CWOverrideRedirect = 1 << 9;   // X11/X.h

    private const string LibX11 = "libX11.so.6";
    private const string LibXfixes = "libXfixes.so.3";

    private delegate int XErrorHandler(IntPtr display, IntPtr errorEvent);

    [DllImport(LibX11)] private static extern IntPtr XOpenDisplay(IntPtr name);
    [DllImport(LibX11)] private static extern int XCloseDisplay(IntPtr display);
    [DllImport(LibX11)] private static extern int XFlush(IntPtr display);
    [DllImport(LibX11)] private static extern int XSync(IntPtr display, bool discard);
    [DllImport(LibX11)] private static extern int XChangeWindowAttributes(IntPtr display, IntPtr window, nuint valueMask, IntPtr attributes);
    [DllImport(LibX11)] private static extern IntPtr XSetErrorHandler(XErrorHandler handler);
    [DllImport(LibX11)] private static extern IntPtr XDefaultRootWindow(IntPtr display);
    [DllImport(LibX11)] private static extern IntPtr XInternAtom(IntPtr display, string name, bool onlyIfExists);
    [DllImport(LibX11)] private static extern int XChangeProperty(IntPtr display, IntPtr window, IntPtr property, IntPtr type, int format, int mode, IntPtr[] data, int count);
    [DllImport(LibX11)] private static extern int XChangeProperty(IntPtr display, IntPtr window, IntPtr property, IntPtr type, int format, int mode, byte[] data, int count);
    [DllImport(LibX11)] private static extern IntPtr XGetSelectionOwner(IntPtr display, IntPtr selection);
    [DllImport(LibX11)] private static extern int XDefaultScreen(IntPtr display);
    [DllImport(LibX11)] private static extern int XSetInputFocus(IntPtr display, IntPtr window, int revertTo, nuint time);
    [DllImport(LibX11)] private static extern int XRaiseWindow(IntPtr display, IntPtr window);
    [DllImport(LibX11)] private static extern int XSendEvent(IntPtr display, IntPtr window, bool propagate, long mask, IntPtr sendEvent);
    [DllImport(LibX11)] private static extern int XSetTransientForHint(IntPtr display, IntPtr window, IntPtr owner);
    [DllImport(LibX11)] private static extern int XDeleteProperty(IntPtr display, IntPtr window, IntPtr property);
    [DllImport(LibX11)] private static extern int XGetWindowProperty(IntPtr display, IntPtr window, IntPtr property, IntPtr longOffset, IntPtr longLength,
        bool delete, IntPtr reqType, out IntPtr actualType, out int actualFormat, out IntPtr nItems, out IntPtr bytesAfter, out IntPtr prop);
    [DllImport(LibX11)] private static extern int XFree(IntPtr data);
    [DllImport(LibX11)] private static extern int XMapWindow(IntPtr display, IntPtr window);
    [DllImport(LibX11)] private static extern int XUnmapWindow(IntPtr display, IntPtr window);
    [DllImport(LibX11)] private static extern int XGetWindowAttributes(IntPtr display, IntPtr window, IntPtr attributes);
    [DllImport(LibX11)] private static extern int XMoveResizeWindow(IntPtr display, IntPtr window, int x, int y, uint width, uint height);
    [DllImport(LibX11)] private static extern int XGetWindowProperty(IntPtr display, IntPtr window, IntPtr property,
        long offset, long length, bool delete, IntPtr reqType, out IntPtr actualType, out int actualFormat,
        out ulong nItems, out ulong bytesAfter, out IntPtr prop);
    [DllImport(LibX11)] private static extern bool XTranslateCoordinates(IntPtr display, IntPtr src, IntPtr dest, int srcX, int srcY,
        out int destX, out int destY, out IntPtr child);

    [DllImport(LibXfixes)] private static extern int XFixesQueryExtension(IntPtr display, out int eventBase, out int errorBase);
    [DllImport(LibXfixes)] private static extern IntPtr XFixesCreateRegion(IntPtr display, IntPtr rectangles, int count);
    [DllImport(LibXfixes)] private static extern void XFixesUnionRegion(IntPtr display, IntPtr destination, IntPtr first, IntPtr second);
    [DllImport(LibXfixes)] private static extern void XFixesSetWindowShapeRegion(IntPtr display, IntPtr window, int shapeKind, int xOffset, int yOffset, IntPtr region);
    [DllImport(LibXfixes)] private static extern void XFixesDestroyRegion(IntPtr display, IntPtr region);

    private static readonly object Gate = new();

    // Serialize X grab setup with overlay requests that inspect the shared X error flag.
    internal static void Synchronize(Action action) { lock (Gate) action(); }

    // Held in a static field on purpose: Xlib keeps the raw function pointer, so letting the
    // delegate be collected turns the next X error into a jump into freed memory.
    private static readonly XErrorHandler ErrorHandler = OnXError;

    private static IntPtr _display;
    private static bool _initialised;
    private static bool _usable;

    /// <summary>True when this process can actually drive the calls below - on Windows (the
    /// <see cref="Win32Overlay"/> shim), or when an X11 display is open and the server offers
    /// XFixes. False on headless Linux CI and under a native Wayland backend, where every method
    /// here is a no-op.</summary>
    internal static bool IsAvailable
    {
        get { if (OperatingSystem.IsWindows()) return true; lock (Gate) { return EnsureDisplay(); } }
    }

    /// <summary>EWMH: a compositing manager owns <c>_NET_WM_CM_S{screen}</c>. Without one the window
    /// manager refuses per-pixel transparency, so a tint would paint an opaque block.</summary>
    internal static bool IsCompositing
    {
        get
        {
            if (OperatingSystem.IsWindows()) return true;   // DWM always composes
            lock (Gate)
            {
                if (!EnsureDisplay()) return false;
                var atom = XInternAtom(_display, $"_NET_WM_CM_S{XDefaultScreen(_display)}", false);
                return XGetSelectionOwner(_display, atom) != IntPtr.Zero;
            }
        }
    }

    internal static void SetPassive(TopLevel window)
    {
        if (TryGet(window, OverlayBackend.Win32, out var hwnd)) Win32Overlay.SetPassive(window, hwnd);
    }

    [DllImport(LibX11)] private static extern int XRestackWindows(IntPtr d, IntPtr[] windows, int count);
    internal static bool HasKwinBlur() // KWin advertises the atom on the root, even with zero data.
    {
        lock (Gate) {
            if (!OperatingSystem.IsLinux() || !EnsureDisplay()) return false; var data = IntPtr.Zero;
            try { return XGetWindowProperty(_display, XDefaultRootWindow(_display), XInternAtom(_display, "_KDE_NET_WM_BLUR_BEHIND_REGION", false), 0L, 0L, false, IntPtr.Zero, out var type, out _, out ulong _, out ulong _, out data) == 0 && type != IntPtr.Zero; }
            finally { if (data != IntPtr.Zero) XFree(data); }
        }
    }
    private static IntPtr[] Children(IntPtr w, out IntPtr parent)
    {
        var data = IntPtr.Zero; parent = IntPtr.Zero;
        try
        {
            if (XQueryTree(_display, w, out _, out parent, out data, out uint count) == 0) return Array.Empty<IntPtr>();
            return Enumerable.Range(0, (int)Math.Min(count, 4096u)).Select(i => Marshal.ReadIntPtr(data, i * IntPtr.Size)).ToArray();
        }
        finally { if (data != IntPtr.Zero) XFree(data); }
    }
    private static IntPtr Frame(IntPtr w)
    {
        var root = XDefaultRootWindow(_display);
        for (int i = 0; i < 32; i++)
        {
            Children(w, out var parent);
            if (parent == root || parent == IntPtr.Zero) return w;
            w = parent;
        }
        return IntPtr.Zero;
    }
    // WPF OverlayService.cs:3213-3248: server-ordered own root frames include override-redirect pictures, unlike _NET_CLIENT_LIST_STACKING.
    internal static IReadOnlyList<BrainDrainKeepClear.BandEntry> VisibleOwnBand(IReadOnlyList<Window> windows)
    {
        if (OperatingSystem.IsWindows()) return Win32Overlay.VisibleOwnBand(windows);
        lock (Gate)
        {
            if (!EnsureDisplay()) return Array.Empty<BrainDrainKeepClear.BandEntry>();
            var frames = new Dictionary<IntPtr, IntPtr>();
            foreach (var w in windows.Where(w => w.IsVisible && w.Topmost && w.WindowState != WindowState.Minimized))
                if (TryGetXid(w, out var id)) frames[Frame(id)] = id;
            return Children(XDefaultRootWindow(_display), out _).Reverse().Where(frames.ContainsKey)
                .Select(f => new BrainDrainKeepClear.BandEntry(frames[f], true, false)).ToArray();
        }
    }
    internal static bool EnableDesktopBlur(Window w)
    {
        if (!SetClickThrough(w, true) || w.ActualTransparencyLevel == WindowTransparencyLevel.None) return false;
        if (OperatingSystem.IsWindows()) return w.ActualTransparencyLevel == WindowTransparencyLevel.Blur;
        if (!TryGetXid(w, out var id)) return false;
        lock (Gate)
        {
            if (!EnsureDisplay() || !IsCompositing) return false;
            var atom = XInternAtom(_display, "_KDE_NET_WM_BLUR_BEHIND_REGION", false);
            if (!HasKwinBlur()) return false;
            _xErrored = false;
            XChangeProperty(_display, id, atom, new IntPtr(6), 32, 0, Array.Empty<IntPtr>(), 0);
            XSync(_display, false);
            return !_xErrored;
        }
    }
    /// <summary>Makes <paramref name="window"/> transparent to the mouse while it keeps drawing,
    /// or gives it back its input. The X11 equivalent of adding and clearing
    /// <c>WS_EX_TRANSPARENT</c>, and reversible at runtime the same way.
    ///
    /// <para>An empty input region passes every event to whatever is underneath; region
    /// <c>None</c> restores the default, which is the window's whole shape. Note this is
    /// strictly more capable than the Win32 original: a NON-empty region would give partial
    /// click-through, which <c>WS_EX_TRANSPARENT</c> cannot express at all.</para></summary>
    /// <returns>False when the platform cannot do this, so callers can branch without catching.</returns>
    internal static bool SetClickThrough(TopLevel window, bool clickThrough)
    {
        if (TryGet(window, OverlayBackend.Win32, out var hwnd)) return Win32Overlay.SetClickThrough(window, hwnd, clickThrough);
        if (!TryGetXid(window, out var xid)) return false;

        lock (Gate)
        {
            if (!EnsureDisplay()) return false;

            _xErrored = false;
            var region = IntPtr.Zero;             // None
            if (clickThrough)
                region = XFixesCreateRegion(_display, IntPtr.Zero, 0);

            if (clickThrough && region == IntPtr.Zero) return false;
            XFixesSetWindowShapeRegion(_display, xid, ShapeInput, 0, 0, region);

            if (region != IntPtr.Zero)
                XFixesDestroyRegion(_display, region);

            XSync(_display, false); // apply the input shape before Avalonia can map the window
            if (!_xErrored) NoteInputRegion(window, clickThrough ? Array.Empty<PixelRect>() : null, 0);
            return !_xErrored;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XRectangle { public short X, Y; public ushort W, H; }

    /// <summary>Partial click-through: only <paramref name="rect"/> (window-relative px) takes input,
    /// null gives the whole window back. X11 has no per-pixel alpha hit-test, so this is how the
    /// attached avatar tube's transparent margin stops swallowing the shell's clicks.</summary>
    internal static bool SetInputRect(TopLevel window, PixelRect? rect)
    {
        if (!TryGetXid(window, out var xid)) return false;
        lock (Gate)
        {
            if (!EnsureDisplay()) return false;
            var region = IntPtr.Zero;
            if (rect is PixelRect r)
            {
                var xr = new XRectangle { X = (short)r.X, Y = (short)r.Y, W = (ushort)Math.Max(0, r.Width), H = (ushort)Math.Max(0, r.Height) };
                var buf = Marshal.AllocHGlobal(Marshal.SizeOf<XRectangle>());
                try { Marshal.StructureToPtr(xr, buf, false); region = XFixesCreateRegion(_display, buf, 1); }
                finally { Marshal.FreeHGlobal(buf); }
            }
            XFixesSetWindowShapeRegion(_display, xid, ShapeInput, 0, 0, region);
            if (region != IntPtr.Zero) XFixesDestroyRegion(_display, region);
            XFlush(_display);
            NoteInputRegion(window, rect is PixelRect one ? new[] { one } : null, 1);
            return true;
        }
    }

    /// <summary>Exact static input region for a tutorial; null restores the whole window.
    /// Windows uses a window region, not the cursor-polled bubble helper.</summary>
    internal static bool SetWindowInputRegion(TopLevel window, PixelRect[]? rects, bool synchronize = false)
    {
        if (TryGet(window, OverlayBackend.Win32, out var hwnd))
            return Win32Overlay.SetWindowInputRegion(window, hwnd, rects);
        var changed = rects is null ? SetClickThrough(window, false) : SetInputRects(window, rects, rects.Length);
        // The initial region must reach the server before Avalonia maps the window on its connection.
        if (changed && synchronize) lock (Gate) { XSync(_display, false); }
        return changed;
    }

    private static IntPtr _rectBuf;   // grown, never freed: one per process, reused every frame
    private static int _rectCap;

    /// <summary>Several input rects (window-relative px); count 0 = fully click-through. Allocation-
    /// free after the first call at a given size, so a per-frame caller (the bubble field) costs
    /// one XFixes request, not garbage.</summary>
    internal static bool SetInputRects(TopLevel window, PixelRect[] rects, int count)
    {
        if (TryGet(window, OverlayBackend.Win32, out var hwnd)) return Win32Overlay.SetInputRects(window, hwnd, rects, count);
        if (!TryGetXid(window, out var xid)) return false;
        lock (Gate)
        {
            if (!EnsureDisplay()) return false;
            if (count > _rectCap)
            {
                if (_rectBuf != IntPtr.Zero) Marshal.FreeHGlobal(_rectBuf);
                _rectCap = Math.Max(count, 64);
                _rectBuf = Marshal.AllocHGlobal(_rectCap * 8);
            }
            for (var i = 0; i < count; i++)
            {
                var r = rects[i];
                Marshal.WriteInt16(_rectBuf, i * 8, (short)r.X);
                Marshal.WriteInt16(_rectBuf, i * 8 + 2, (short)r.Y);
                Marshal.WriteInt16(_rectBuf, i * 8 + 4, (short)(ushort)Math.Max(0, r.Width));
                Marshal.WriteInt16(_rectBuf, i * 8 + 6, (short)(ushort)Math.Max(0, r.Height));
            }
            // The bubble field sends one band per pixel row of every hit disc: build big regions in
            // 1024-rectangle requests and union them, so no single request outgrows a server without
            // BIG-REQUESTS (restack b131, #4015).
            var region = XFixesCreateRegion(_display, count > 0 ? _rectBuf : IntPtr.Zero, Math.Min(count, 1024));
            for (int i = 1024; i < count; i += 1024)
            {
                var chunk = XFixesCreateRegion(_display, IntPtr.Add(_rectBuf, i * 8), Math.Min(count - i, 1024));
                XFixesUnionRegion(_display, region, region, chunk);
                XFixesDestroyRegion(_display, chunk);
            }
            XFixesSetWindowShapeRegion(_display, xid, ShapeInput, 0, 0, region);
            XFixesDestroyRegion(_display, region);
            XFlush(_display);
            NoteInputRegion(window, rects, count);
            return true;
        }
    }

    /// <summary>The input region last given to a window on X11, kept so the app can tell where its own windows take
    /// the mouse (Super Scrawl leaves those out of the words' region, as WPF's MaySwallow lets CCP's own windows
    /// keep their clicks). No entry = the whole window, the X default.</summary>
    private sealed class InputRegion { internal PixelRect[] Rects = Array.Empty<PixelRect>(); internal int Count; }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TopLevel, InputRegion> InputRegions = new();

    /// <param name="rects">Null: the whole window again; empty: click-through.</param>
    private static void NoteInputRegion(TopLevel window, PixelRect[]? rects, int count)
    {
        lock (InputRegions)
        {
            if (rects == null) { InputRegions.Remove(window); return; }
            var region = InputRegions.GetOrCreateValue(window);
            count = Math.Min(count, rects.Length);
            if (region.Rects.Length < count) region.Rects = new PixelRect[Math.Max(count, region.Rects.Length * 2)];
            Array.Copy(rects, region.Rects, count);
            region.Count = count;
        }
    }

    /// <summary>Window-relative px rects the window takes the mouse over (empty = click-through), or null for
    /// the whole window (nothing set, or set back).</summary>
    internal static IReadOnlyList<PixelRect>? InputRegionOf(TopLevel window)
    {
        lock (InputRegions)
            return InputRegions.TryGetValue(window, out var region) ? new ArraySegment<PixelRect>(region.Rects, 0, region.Count).ToArray() : null;
    }

    /// <summary>Takes <paramref name="window"/> out of the window manager's hands: no frame, no
    /// focus, no taskbar entry, no WM layer policy - the X11 form of a Win32 tool/topmost overlay.
    ///
    /// <para><b>Must run before <c>Show()</c>.</b> The WM decides whether to manage a window when
    /// it maps, so setting this on a mapped window changes nothing until the next map. Avalonia's
    /// X11 backend creates the XID in the <c>Window</c> constructor and maps only in <c>Show()</c>
    /// (proved by <c>--overlay-check</c>, which reads map_state before showing).</para>
    ///
    /// <para><b>XSync, not XFlush.</b> This display is a different connection from Avalonia's, and
    /// the server orders requests per connection only. A flushed-but-unprocessed request could
    /// land after Avalonia's XMapWindow; XSync returns once the server has applied it.</para>
    ///
    /// <para><b>Why this also places the window.</b> Until override-redirect is set, every
    /// ConfigureWindow on the window is redirected to the WM as a ConfigureRequest, and the WM
    /// replays it whenever it gets round to it. Avalonia's X11 <c>Position</c> setter issues one
    /// (x/y), and its DPI rescale on that move issues another carrying the 300x200-logical default
    /// size. Set <c>Position</c> first and KWin can replay that stale size AFTER Show() has
    /// configured the real one - measured on XWayland: 537x358 overlays on the non-primary
    /// screens in 14 of 25 runs, 0 of 25 with this order. So override-redirect goes on before
    /// any geometry, and geometry is set here so no caller can get the order wrong. Width/Height
    /// use the target screen scaling, including when it differs from the initial window monitor.</para></summary>
    /// <param name="bounds">Where the overlay goes, in screen pixels (e.g. <c>Screen.Bounds</c>).
    /// Applied on every platform; only the override-redirect part is X11-only.</param>
    /// <returns>False when the platform cannot do this (no XID, no display, not 64-bit) or the server refused it.</returns>
    /// <param name="passive">A toast that takes clicks but never focus: Windows keeps WS_EX_NOACTIVATE
    /// (X11 override-redirect already never takes focus).</param>
    /// <param name="topmost">Windows stacking band; false demotes as WPF ChaosWindowZ.cs:50 does.</param>
    internal static bool SetOverrideRedirect(Window window, PixelRect bounds, bool passive = false, bool topmost = true)
    {
        var ok = SetOverrideRedirect(window, passive, topmost);
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Position = bounds.Position;
        var scale = BoundsScaling(window, bounds);
        window.Width = bounds.Width / scale;
        window.Height = bounds.Height / scale;
        TrackPhysicalBounds(window, bounds);
        return ok;
    }

    private sealed class PhysicalBoundsState
    {
        internal PixelRect Bounds;
        internal bool Hooked;
        internal bool Reconciling;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Window, PhysicalBoundsState> TrackedBounds = new();

    /// <summary>
    /// On real X11 (where <see cref="TryGetXid"/> succeeds), Avalonia windows on XWayland can map with
    /// <c>DesktopScaling == 1</c> while <c>Screen.Scaling &gt; 1</c>. Keep <see cref="BoundsScaling"/> pre-map
    /// (preserving mixed-DPI Windows placement and headless tests), and reconcile DIP geometry against
    /// <c>window.DesktopScaling</c> plus native X11 geometry once mapped and on scaling changes.
    /// </summary>
    internal static void TrackPhysicalBounds(Window window, PixelRect bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 || !TryGetXid(window, out _)) return;
        var state = TrackedBounds.GetOrCreateValue(window);
        state.Bounds = bounds;
        if (!state.Hooked)
        {
            state.Hooked = true;
            window.Opened += (_, _) => ReconcilePhysicalBounds(window);
            window.ScalingChanged += (_, _) =>
            {
                if (window.IsVisible && !ConditioningControlPanel.Services.UI.DisplayChangeCoordinator.SpawnsSuppressed)
                    ReconcilePhysicalBounds(window);
            };
        }
        if (window.IsVisible) ReconcilePhysicalBounds(window);
    }

    internal static void ReconcilePhysicalBounds(Window window)
    {
        if (!TrackedBounds.TryGetValue(window, out var state) || state.Reconciling) return;
        var bounds = state.Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0 || !TryGetXid(window, out var xid)) return;
        state.Reconciling = true;
        try
        {
            var scale = window.DesktopScaling > 0 ? window.DesktopScaling : 1.0;
            window.Position = bounds.Position;
            window.Width = bounds.Width / scale;
            window.Height = bounds.Height / scale;
            MoveResizeX11(xid, bounds);
        }
        finally { state.Reconciling = false; }
    }

    internal static bool MoveResize(TopLevel window, PixelRect bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 || !TryGetXid(window, out var xid)) return false;
        return MoveResizeX11(xid, bounds);
    }

    private static IntPtr _fullscreenAtomDisplay;
    private static IntPtr _atomWindowType;
    private static readonly IntPtr[] NormalWindowTypeAtoms = new IntPtr[1];

    /// <summary>Prepares a fullscreen monitor window (e.g. eye-tracking calibration) on real X11.
    /// Clears any WM_TRANSIENT_FOR hint and ensures _NET_WM_WINDOW_TYPE_NORMAL before moving to the
    /// target monitor so KWin/Mutter honor fullscreen placement over panels instead of centering a modal dialog
    /// over its owner. Returns true on real X11, false on Win32 and headless.</summary>
    internal static bool PrepareFullscreenMonitorWindow(TopLevel window, PixelRect bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return false;
        if (TryGet(window, OverlayBackend.Win32, out _)) return false;
        if (!TryGetXid(window, out var xid)) return false;
        lock (Gate)
        {
            if (!EnsureDisplay()) return false;
            if (_fullscreenAtomDisplay != _display)
            {
                _atomWindowType = XInternAtom(_display, "_NET_WM_WINDOW_TYPE", false);
                NormalWindowTypeAtoms[0] = XInternAtom(_display, "_NET_WM_WINDOW_TYPE_NORMAL", false);
                _fullscreenAtomDisplay = _display;
            }
            _xErrored = false;
            XDeleteProperty(_display, xid, (IntPtr)68 /* XA_WM_TRANSIENT_FOR */);
            XChangeProperty(_display, xid, _atomWindowType, (IntPtr)4 /* XA_ATOM */, 32, 0 /* PropModeReplace */,
                NormalWindowTypeAtoms, 1);
            XMoveResizeWindow(_display, xid, bounds.X, bounds.Y,
                (uint)Math.Max(1, bounds.Width), (uint)Math.Max(1, bounds.Height));
            XSync(_display, false);
            return !_xErrored;
        }
    }

    private static bool MoveResizeX11(IntPtr xid, PixelRect bounds)
    {
        lock (Gate)
        {
            if (!EnsureDisplay()) return false;
            _xErrored = false;
            XMoveResizeWindow(_display, xid, bounds.X, bounds.Y,
                (uint)Math.Max(1, bounds.Width), (uint)Math.Max(1, bounds.Height));
            XSync(_display, false);
            return !_xErrored;
        }
    }

    /// <summary>The DIP factor <see cref="SetOverrideRedirect(Window, PixelRect, bool, bool)"/> sizes a
    /// window spanning <paramref name="bounds"/> with: the scaling of the screen under its centre.</summary>
    internal static double BoundsScaling(Window window, PixelRect bounds)
    {
        var center = new PixelPoint(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        var screen = ScreenList.Enumerate(window).FirstOrDefault(s => s.Bounds.Contains(center));
        return screen is { Scaling: > 0 } ? screen.Scaling : window.DesktopScaling;
    }

    internal static bool SetOverrideRedirect(TopLevel window, bool passive, bool topmost = true)
    {
        if (TryGet(window, OverlayBackend.Win32, out var hwnd)) return Win32Overlay.SetOverrideRedirect(window, hwnd, passive, topmost);
        // The struct offsets below are the LP64 layout (x86_64, arm64).
        if (IntPtr.Size != 8 || !TryGetXid(window, out var xid)) return false;

        lock (Gate)
        {
            if (!EnsureDisplay()) return false;

            // XSetWindowAttributes: 112 bytes, override_redirect (Bool = int) at 88 - offsetof()
            // against the real headers on x86_64. Only the field named in the mask is read.
            var attrs = Marshal.AllocHGlobal(XSetWindowAttributesSize);
            try
            {
                for (var i = 0; i < XSetWindowAttributesSize; i += IntPtr.Size) Marshal.WriteIntPtr(attrs, i, IntPtr.Zero);
                Marshal.WriteInt32(attrs, 88, 1);
                var type = OverlayWindowType(WindowManagerName);   // before the error flag: its reads are not this request
                _xErrored = false;
                XChangeWindowAttributes(_display, xid, CWOverrideRedirect, attrs);
                var cls = System.Text.Encoding.ASCII.GetBytes(OverlayWmClass + "\0" + OverlayWmClass + "\0");
                XChangeProperty(_display, xid, (IntPtr)67 /* XA_WM_CLASS */, (IntPtr)31 /* XA_STRING */, 8, 0 /* PropModeReplace */, cls, cls.Length);
                if (type != null)
                    XChangeProperty(_display, xid, XInternAtom(_display, "_NET_WM_WINDOW_TYPE", false), (IntPtr)4 /* XA_ATOM */, 32, 0,
                        new[] { XInternAtom(_display, type, false) }, 1);
                XSync(_display, false);
                return !_xErrored; // e.g. BadWindow: the server refused the request
            }
            finally { Marshal.FreeHGlobal(attrs); }
        }
    }

    private sealed record SavedOverrideProperties(IntPtr[] WindowTypes, byte[]? WmClass);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TopLevel, SavedOverrideProperties> SavedWindowProperties = new();

    /// <summary>Toggles X11 override-redirect on a window across attach/detach transitions (unmapping
    /// while mapped so the WM stops or starts managing it), preserving pre-existing window type atoms
    /// and restoring WM_CLASS / WM_TRANSIENT_FOR cleanly.</summary>
    internal static bool SetOverrideRedirectMode(TopLevel window, bool overrideRedirect, TopLevel? transientOwner = null)
    {
        if (IntPtr.Size != 8 || !TryGetXid(window, out var xid)) return false;
        var ownerXid = IntPtr.Zero;
        if (!overrideRedirect && transientOwner != null && !TryGetXid(transientOwner, out ownerXid)) return false;

        lock (Gate)
        {
            if (!EnsureDisplay()) return false;
            var attrsBuf = Marshal.AllocHGlobal(XWindowAttributesSize);
            var setAttrs = Marshal.AllocHGlobal(XSetWindowAttributesSize);
            try
            {
                bool wasMapped = window is Window { IsVisible: true };
                bool currentOverride = false;
                bool haveAttrs = XGetWindowAttributes(_display, xid, attrsBuf) != 0;
                if (haveAttrs)
                {
                    wasMapped = Marshal.ReadInt32(attrsBuf, OffMapState) != 0;
                    currentOverride = Marshal.ReadInt32(attrsBuf, OffOverrideRedirect) != 0;
                }

                for (var i = 0; i < XSetWindowAttributesSize; i += IntPtr.Size) Marshal.WriteIntPtr(setAttrs, i, IntPtr.Zero);
                Marshal.WriteInt32(setAttrs, 88, overrideRedirect ? 1 : 0);

                var typeAtom = XInternAtom(_display, "_NET_WM_WINDOW_TYPE", false);
                var kdeAtom = XInternAtom(_display, "_KDE_NET_WM_WINDOW_TYPE_OVERRIDE", false);
                var wmType = overrideRedirect ? OverlayWindowType(WindowManagerName) : null;
                var overlayTypeAtom = wmType != null ? XInternAtom(_display, wmType, false) : IntPtr.Zero;

                _xErrored = false;
                bool needRemap = wasMapped && (!haveAttrs || currentOverride != overrideRedirect);
                if (needRemap)
                {
                    XUnmapWindow(_display, xid);
                    XSync(_display, false);
                }

                if (overrideRedirect)
                {
                    var existing = ReadLongs(xid, typeAtom, (IntPtr)4 /* XA_ATOM */);
                    if (!SavedWindowProperties.TryGetValue(window, out _))
                    {
                        var existingClass = ReadBytes(xid, (IntPtr)67 /* XA_WM_CLASS */, (IntPtr)31 /* XA_STRING */);
                        SavedWindowProperties.Add(window, new SavedOverrideProperties(existing, existingClass));
                    }
                    if (overlayTypeAtom != IntPtr.Zero)
                    {
                        var updated = WithAtom(existing, overlayTypeAtom);
                        if (updated != null)
                            XChangeProperty(_display, xid, typeAtom, (IntPtr)4, 32, 0, updated, updated.Length);
                    }
                    var cls = System.Text.Encoding.ASCII.GetBytes(OverlayWmClass + "\0" + OverlayWmClass + "\0");
                    XChangeProperty(_display, xid, (IntPtr)67 /* XA_WM_CLASS */, (IntPtr)31 /* XA_STRING */, 8, 0, cls, cls.Length);
                    XDeleteProperty(_display, xid, (IntPtr)68 /* XA_WM_TRANSIENT_FOR */);
                    XChangeWindowAttributes(_display, xid, CWOverrideRedirect, setAttrs);
                }
                else
                {
                    if (!haveAttrs || currentOverride)
                        XChangeWindowAttributes(_display, xid, CWOverrideRedirect, setAttrs);
                    if (SavedWindowProperties.TryGetValue(window, out var saved))
                    {
                        var savedTypes = saved.WindowTypes;
                        var current = ReadLongs(xid, typeAtom, (IntPtr)4 /* XA_ATOM */);
                        if (Array.IndexOf(current, kdeAtom) >= 0)
                            savedTypes = WithAtom(savedTypes, kdeAtom) ?? savedTypes;
                        if (savedTypes.Length > 0)
                            XChangeProperty(_display, xid, typeAtom, (IntPtr)4, 32, 0, savedTypes, savedTypes.Length);
                        else
                            XDeleteProperty(_display, xid, typeAtom);
                        if (saved.WmClass is { Length: > 0 } wmClass)
                            XChangeProperty(_display, xid, (IntPtr)67 /* XA_WM_CLASS */, (IntPtr)31 /* XA_STRING */, 8, 0, wmClass, wmClass.Length);
                        else
                            XDeleteProperty(_display, xid, (IntPtr)67 /* XA_WM_CLASS */);
                        SavedWindowProperties.Remove(window);
                    }
                    if (ownerXid != IntPtr.Zero) XSetTransientForHint(_display, xid, ownerXid);
                    else XDeleteProperty(_display, xid, (IntPtr)68 /* XA_WM_TRANSIENT_FOR */);
                }

                if (needRemap) XMapWindow(_display, xid);
                XSync(_display, false);
                return !_xErrored;
            }
            finally
            {
                Marshal.FreeHGlobal(attrsBuf);
                Marshal.FreeHGlobal(setAttrs);
            }
        }
    }

    /// <summary>WM_CLASS (name and class) of every override-redirect overlay, so blur / rounded-corner
    /// effects' window-class exclude lists can name the overlays without the app's main window.</summary>
    internal const string OverlayWmClass = "ccp-overlay";

    /// <summary>The <c>_NET_WM_WINDOW_TYPE</c> an override-redirect overlay gets under <paramref name="wmName"/>,
    /// null = keep Avalonia's NORMAL (ccp-bugs#1609). KWin takes an unmanaged window's type straight from
    /// this property (x11window.cpp X11Window::windowType), and third-party KWin effects decorate every
    /// NORMAL window: KDE-Rounded-Corners outlines Normal/Dialog (Window.cpp hasEffect), Better Blur DX's
    /// force blur skips only desktop, dock and popup types (window.cpp neverForceBlur). A tooltip is a
    /// popup to both, and stock KWin effects already treat unmanaged windows as popups (fadingpopups).
    /// KWin only: picom's sample config dims tooltips, and no other WM runs these effects.</summary>
    internal static string? OverlayWindowType(string? wmName)
        => wmName == "KWin" ? "_NET_WM_WINDOW_TYPE_TOOLTIP" : null;

    /// <summary>X11 ownership, the form of Win32 GWL_HWNDPARENT that window managers keep: a
    /// window with WM_TRANSIENT_FOR set is stacked directly above its owner, raised and lowered
    /// with it, and goes behind other applications with it (ICCCM 4.1.2.6). Null clears it.
    /// X11-only: false on Windows, headless and native Wayland, where nothing is changed.</summary>
    internal static bool SetTransientFor(TopLevel window, TopLevel? owner)
    {
        if (!TryGetXid(window, out var xid)) return false;
        var ownerXid = IntPtr.Zero;
        if (owner != null && !TryGetXid(owner, out ownerXid)) return false;
        lock (Gate)
        {
            if (!EnsureDisplay()) return false;
            _xErrored = false;
            if (ownerXid != IntPtr.Zero) XSetTransientForHint(_display, xid, ownerXid);
            else XDeleteProperty(_display, xid, (IntPtr)68 /* XA_WM_TRANSIENT_FOR, X11/Xatom.h */);
            XSync(_display, false);   // a different connection from Avalonia's: land before its XMapWindow
            return !_xErrored;
        }
    }

    /// <summary>Native ownership on either backend: WM_TRANSIENT_FOR on X11, GWL_HWNDPARENT on
    /// Windows (<see cref="Win32Overlay.SetOwner"/>). Null clears it. For a window whose Windows
    /// behaviour is meant to match WPF's raw-owner windows (the tube's speech bubble); the tube itself
    /// keeps the X11-only <see cref="SetTransientFor"/>. False headless and before either has a handle.</summary>
    internal static bool SetOwner(TopLevel window, TopLevel? owner)
    {
        if (TryGet(window, OverlayBackend.Win32, out var hwnd))
        {
            var ownerHwnd = IntPtr.Zero;
            if (owner != null && !TryGet(owner, OverlayBackend.Win32, out ownerHwnd)) return false;
            return Win32Overlay.SetOwner(hwnd, ownerHwnd);
        }
        return SetTransientFor(window, owner);
    }

    /// <summary>The name the running EWMH window manager gives itself (<c>_NET_SUPPORTING_WM_CHECK</c> →
    /// <c>_NET_WM_NAME</c>), e.g. "Weston WM" under WSLg, "Openbox", "Xfwm4". Null when there is no X
    /// display or no EWMH manager yet; a found name is cached, a miss is asked again next time.</summary>
    internal static string? WindowManagerName
    {
        get
        {
            if (OperatingSystem.IsWindows()) return null;
            lock (Gate)
            {
                if (_wmName != null) return _wmName;
                if (!EnsureDisplay()) return null;
                var root = XDefaultRootWindow(_display);
                var check = ReadLongs(root, XInternAtom(_display, "_NET_SUPPORTING_WM_CHECK", false), (IntPtr)33 /* XA_WINDOW */);
                if (check.Length == 0 || check[0] == IntPtr.Zero) return null;
                var name = ReadString(check[0], XInternAtom(_display, "_NET_WM_NAME", false), XInternAtom(_display, "UTF8_STRING", false));
                return _wmName = string.IsNullOrEmpty(name) ? null : name;
            }
        }
    }
    private static string? _wmName;

    /// <summary>Asks a Weston-family X window manager (WSLg's, plain Weston's) to draw NO shadow around
    /// <paramref name="window"/>: appends <c>_KDE_NET_WM_WINDOW_TYPE_OVERRIDE</c> to its
    /// <c>_NET_WM_WINDOW_TYPE</c>, keeping any type already there first.
    ///
    /// <para><b>Why.</b> Weston's xwm (xwayland/window-manager.c, weston_wm_window_draw_decoration)
    /// reparents every managed window into a frame 32 px larger on each side and, for an
    /// undecorated window, paints a blurred shadow tile across that frame. Under a per-pixel
    /// transparent client the tile shows through: the dim "ghost" rectangle with a shadow around the
    /// tube, EMI and every transparent card. The only per-window switch in that code is this KDE
    /// type (read_properties sets <c>no_shadow</c> and the frame is then left fully transparent).
    /// A bounding shape does not help: it clips the client, not the frame, and exposes more of the
    /// tile (measured on WSLg 1.0.79, 11-06).</para>
    ///
    /// <para><b>Before <c>Show()</c>.</b> xwm reads the type when the window maps and draws the
    /// frame then; set later, the shadow already painted stays. XSync so it lands before Avalonia's
    /// XMapWindow on its own connection. Weston takes the FIRST atom as the window's type, and no
    /// type and an unknown type behave the same there, so map, focus and transient handling are
    /// unchanged. X11-only: false on Windows, headless and native Wayland.</para></summary>
    internal static bool SetNoFrameShadow(TopLevel window)
    {
        if (!TryGetXid(window, out var xid)) return false;
        lock (Gate)
        {
            if (!EnsureDisplay()) return false;
            var typeAtom = XInternAtom(_display, "_NET_WM_WINDOW_TYPE", false);
            var kde = XInternAtom(_display, "_KDE_NET_WM_WINDOW_TYPE_OVERRIDE", false);
            _xErrored = false;
            var types = WithAtom(ReadLongs(xid, typeAtom, (IntPtr)4 /* XA_ATOM */), kde);
            if (types == null) return true;   // already there
            XChangeProperty(_display, xid, typeAtom, (IntPtr)4, 32, 0 /* PropModeReplace */, types, types.Length);
            XSync(_display, false);
            return !_xErrored;
        }
    }

    /// <summary>Where <paramref name="window"/>'s client area is on the root RIGHT NOW, asked of the server
    /// (XTranslateCoordinates). Avalonia's cached Position only moves when the WM sends a ConfigureNotify,
    /// which openbox and others do only when an interactive move ENDS. False when not X11.</summary>
    internal static bool TryGetRootOrigin(TopLevel window, out PixelPoint origin)
    {
        origin = default;
        if (!TryGetXid(window, out var xid)) return false;
        lock (Gate)
        {
            if (!EnsureDisplay()) return false;
            _xErrored = false;
            if (!XTranslateCoordinates(_display, xid, XDefaultRootWindow(_display), 0, 0, out var x, out var y, out _) || _xErrored)
                return false;
            origin = new PixelPoint(x, y);
            return true;
        }
    }

    /// <summary>Read back from the server: <paramref name="window"/>'s <c>_NET_WM_WINDOW_TYPE</c> carries the
    /// no-shadow type (probes). False when not X11.</summary>
    internal static bool HasNoFrameShadowHint(TopLevel window)
    {
        if (!TryGetXid(window, out var xid)) return false;
        lock (Gate)
        {
            if (!EnsureDisplay()) return false;
            var kde = XInternAtom(_display, "_KDE_NET_WM_WINDOW_TYPE_OVERRIDE", false);
            return Array.IndexOf(ReadLongs(xid, XInternAtom(_display, "_NET_WM_WINDOW_TYPE", false), (IntPtr)4), kde) >= 0;
        }
    }

    /// <summary><paramref name="existing"/> with <paramref name="atom"/> appended, or null when it is
    /// already in the list (nothing to write). Pure, so the merge is testable without a server.</summary>
    internal static IntPtr[]? WithAtom(System.Collections.Generic.IReadOnlyList<IntPtr> existing, IntPtr atom)
    {
        foreach (var a in existing) if (a == atom) return null;
        var list = new IntPtr[existing.Count + 1];
        for (var i = 0; i < existing.Count; i++) list[i] = existing[i];
        list[existing.Count] = atom;
        return list;
    }

    /// <summary>A format-32 property as C longs (Xlib hands 32-bit items back in longs). Empty when
    /// unset. Caller holds <see cref="Gate"/>.</summary>
    private static IntPtr[] ReadLongs(IntPtr xid, IntPtr property, IntPtr type)
    {
        if (XGetWindowProperty(_display, xid, property, IntPtr.Zero, (IntPtr)64, false, type,
                out _, out var format, out var n, out _, out var data) != 0) return Array.Empty<IntPtr>();
        try
        {
            if (format != 32 || data == IntPtr.Zero) return Array.Empty<IntPtr>();
            var items = new IntPtr[(int)n];
            for (var i = 0; i < items.Length; i++) items[i] = Marshal.ReadIntPtr(data, i * IntPtr.Size);
            return items;
        }
        finally { if (data != IntPtr.Zero) XFree(data); }
    }

    private static byte[]? ReadBytes(IntPtr xid, IntPtr property, IntPtr type)
    {
        if (XGetWindowProperty(_display, xid, property, IntPtr.Zero, (IntPtr)256, false, type,
                out _, out var format, out var n, out _, out var data) != 0) return null;
        try
        {
            if (format != 8 || data == IntPtr.Zero) return null;
            var bytes = new byte[(int)n];
            if (bytes.Length > 0) Marshal.Copy(data, bytes, 0, bytes.Length);
            return bytes;
        }
        finally { if (data != IntPtr.Zero) XFree(data); }
    }

    private static string? ReadString(IntPtr xid, IntPtr property, IntPtr type)
    {
        if (XGetWindowProperty(_display, xid, property, IntPtr.Zero, (IntPtr)256, false, type,
                out _, out var format, out var n, out _, out var data) != 0) return null;
        try { return format == 8 && data != IntPtr.Zero ? Marshal.PtrToStringUTF8(data, (int)n) : null; }
        finally { if (data != IntPtr.Zero) XFree(data); }
    }

    internal static Action<TopLevel>? RaiseRequestedForTests; // Headless call-order observation only.

    /// <summary>Test seam: stands in for <see cref="WmCannotKeepAbove"/> (headless has no window manager).</summary>
    internal static Func<bool>? WmCannotKeepAboveForTests;
    /// <summary>Headless call-order observation of <see cref="Remap"/>.</summary>
    internal static Action<TopLevel>? RemapRequestedForTests;
    private static bool? _wmCannotKeepAbove;

    /// <summary>
    /// The running window manager publishes <c>_NET_SUPPORTED</c> WITHOUT <c>_NET_WM_STATE_ABOVE</c>,
    /// so <c>Window.Topmost</c> holds nothing: any click on a normal window brings it over a "topmost"
    /// one. That is WSLg's Weston (measured 11-06: MOVERESIZE, STATE with FULLSCREEN/MAXIMIZED only,
    /// ACTIVE_WINDOW, FRAME_EXTENTS), where each X window is a Windows RAIL window whose z-order
    /// Windows decides; there XRaiseWindow, _NET_RESTACK_WINDOW, _NET_ACTIVE_WINDOW and
    /// WM_TRANSIENT_FOR all leave the Windows z-order alone and only a fresh map lands on top
    /// (scratchpad showquiet/xprobe.py). False with no WM at all, on a WM that keeps the layer
    /// (openbox, xfwm4, KWin, Mutter), on Windows and headless. Read once per process.
    /// </summary>
    internal static bool WmCannotKeepAbove
    {
        get
        {
            if (WmCannotKeepAboveForTests is { } seam) return seam();
            if (OperatingSystem.IsWindows()) return false;
            lock (Gate)
            {
                if (_wmCannotKeepAbove is bool known) return known;
                if (!EnsureDisplay()) return false;   // not cached: no display yet is not an answer
                var supported = XInternAtom(_display, "_NET_SUPPORTED", false);
                var above = XInternAtom(_display, "_NET_WM_STATE_ABOVE", false);
                bool listed = false, any = false;
                if (XGetWindowProperty(_display, XDefaultRootWindow(_display), supported, 0L, 4096L, false, (IntPtr)4 /* XA_ATOM */,
                        out _, out var format, out var n, out _, out var prop) == 0 && prop != IntPtr.Zero)
                {
                    try
                    {
                        any = format == 32 && n > 0;
                        for (ulong i = 0; any && i < n && !listed; i++)
                            listed = Marshal.ReadIntPtr(prop, (int)i * IntPtr.Size) == above;   // format-32 items are longs
                    }
                    finally { XFree(prop); }
                }
                _wmCannotKeepAbove = any && !listed;
                if (_wmCannotKeepAbove == true)
                    Log.Information("X11: the window manager does not keep windows above others (no _NET_WM_STATE_ABOVE); topmost windows are re-mapped to stay on top");
                return _wmCannotKeepAbove.Value;
            }
        }
    }

    /// <summary>Unmap and map <paramref name="window"/> again, so it lands on top of the stack where
    /// the window manager cannot keep a window above (<see cref="WmCannotKeepAbove"/>). The window's
    /// attributes, override-redirect, input shape and properties survive; nothing is activated.
    /// False on Windows, headless and native Wayland.</summary>
    internal static bool Remap(TopLevel window)
    {
        RemapRequestedForTests?.Invoke(window);
        if (!TryGetXid(window, out var xid)) return false;
        lock (Gate)
        {
            if (!EnsureDisplay()) return false;
            _xErrored = false;
            XUnmapWindow(_display, xid);
            XSync(_display, false);   // the unmap lands (and reaches the WM) before the new map
            XMapWindow(_display, xid);
            XFlush(_display);
            return !_xErrored;
        }
    }

    // Called on the watchdog worker with a cached XID, never through Avalonia's dispatcher.
    internal static void ReleaseWedgedWindow(IntPtr xid)
    {
        lock (Gate)
        {
            if (!EnsureDisplay()) return;
            XUnmapWindow(_display, xid);
            XFlush(_display);
        }
    }

    /// <summary>The lock card dead-man's switch (WPF LockCardWindow EmergencyDrop): unmaps each cover
    /// over a connection opened, used and closed on the calling thread. It never takes <see cref="Gate"/>
    /// or the shared display, so a UI thread wedged inside an overlay call that holds them cannot hold
    /// up the drop. Returns how many unmap requests reached the server.</summary>
    internal static int UnmapOnOwnConnection(IntPtr[] xids)
    {
        if (xids.Length == 0 || OperatingSystem.IsWindows()) return 0;
        IntPtr display;
        try { display = XOpenDisplay(IntPtr.Zero); }
        catch (DllNotFoundException) { return 0; }
        if (display == IntPtr.Zero) return 0;
        try
        {
            foreach (var xid in xids) if (xid != IntPtr.Zero) XUnmapWindow(display, xid);
            // A stale XID raises BadWindow through the process-wide handler, which logs and continues.
            XSync(display, false);
            return xids.Length;
        }
        finally { XCloseDisplay(display); }
    }

    // WPF ChaosWindowZ.cs:47-50: explicitly leave the native topmost band on every request.
    internal static bool Demote(TopLevel window) =>
        TryGet(window, OverlayBackend.Win32, out var hwnd) && Win32Overlay.SetStacking(hwnd, false);

    /// <summary>WPF OverlayService.cs:3376-3381: repin at the top without activation.
    /// Managed clients can be reparented: ask the WM to raise the client and also raise its
    /// root-level frame. Override-redirect windows are already children of root.</summary>
    internal static bool Raise(TopLevel window)
    {
        var raised = RaiseOne(window);
        LiftKeptOnTop(except: window);
        return raised;
    }

    private static bool RaiseOne(TopLevel window)
    {
        RaiseRequestedForTests?.Invoke(window);
        if (TryGet(window, OverlayBackend.Win32, out var hwnd)) return Win32Overlay.Raise(hwnd);
        return TryGetXid(window, out var xid) && RaiseX11(xid);
    }

    /// <summary>Surfaces no raise may leave covered, bottom to top: every open lock card, the leash panic hold
    /// ring, then Lockdown's emergency exit (the list BlinkTrainerSession.ProtectedWindows guards), each only while
    /// visible and topmost, so nothing outside the topmost band is pinned into it. Preview bug 41, ccp-bugs #1881:
    /// the bouncing text's 0.5 s raise of the shared effect window covered an open lock card until the 5 s forced
    /// pass raised the card back, so the card flashed. Swapped by tests.</summary>
    internal static Func<IEnumerable<TopLevel>> KeptOnTop = DefaultKeptOnTop;

    private static IEnumerable<TopLevel> DefaultKeptOnTop()
    {
        foreach (var w in global::ConditioningControlPanel.Avalonia.Views.Windows.LockCardWindow.OpenCards) yield return w;
        if (global::ConditioningControlPanel.Avalonia.Views.Controls.Leash.LeashHoldRing.Current is { } ring) yield return ring;
        if (global::ConditioningControlPanel.Avalonia.Views.Windows.EmergencyExitWindow.Current is { } exit) yield return exit;
    }

    /// <summary>The <see cref="KeptOnTop"/> surfaces that are visible and topmost, as Windows HWNDs (empty elsewhere),
    /// for the overlay z-order hook (<see cref="Win32Overlay.UnderKept"/>, preview bug 51).</summary>
    internal static IReadOnlyList<IntPtr> KeptOnTopHandles()
    {
        var handles = new List<IntPtr>();
        foreach (var w in KeptOnTop())
            if (w is Window { IsVisible: true, Topmost: true } && TryGet(w, OverlayBackend.Win32, out var hwnd)) handles.Add(hwnd);
        return handles;
    }

    /// <summary>Raise every <see cref="KeptOnTop"/> surface back over whatever was just raised or shown, in order.
    /// A raise of one of those surfaces lifts nothing (lifting the cards after the exit would cover the exit).</summary>
    internal static void LiftKeptOnTop(TopLevel? except = null)
    {
        TopLevel[] kept;
        try { kept = KeptOnTop().Where(w => w is Window { IsVisible: true, Topmost: true }).ToArray(); }
        catch (Exception ex) { Serilog.Log.Debug("Overlay raise: protected surfaces unreadable: {E}", ex.Message); return; }
        if (kept.Length == 0 || (except != null && Array.IndexOf(kept, except) >= 0)) return;
        foreach (var w in kept)
        {
            try { RaiseOne(w); }
            catch (Exception ex) { Serilog.Log.Debug("Overlay raise: protected raise failed: {E}", ex.Message); }
        }
    }

    // The native-handle entry point also lets a dedicated X11 test exercise a reparenting WM.
    internal static bool RaiseX11(IntPtr xid)
    {
        if (xid == IntPtr.Zero) return false;
        lock (Gate)
        {
            if (!EnsureDisplay()) return false;
            _xErrored = false;
            var frame = Frame(xid);
            if (frame == IntPtr.Zero || _xErrored) return false;
            // A WM that redirects configure requests manages the client, not its frame.
            // Some WMs do not redirect requests for their frame; raise that too. For an
            // override-redirect window the client is already the root-level frame.
            XRaiseWindow(_display, xid);
            if (frame != xid) XRaiseWindow(_display, frame);
            XSync(_display, false);
            return !_xErrored;
        }
    }

    /// <summary>Raise a WM-managed topmost window without activating it. The window manager
    /// raises its frame, including on reparenting X11 desktops. Override-redirect windows use Raise.</summary>
    internal static bool RaiseManaged(TopLevel window)
    {
        if (TryGet(window, OverlayBackend.Win32, out var hwnd)) return Win32Overlay.Raise(hwnd);
        if (IntPtr.Size != 8 || !TryGetXid(window, out var xid)) return false;
        lock (Gate)
        {
            if (!EnsureDisplay()) return false;
            var e = Marshal.AllocHGlobal(XEventSize);
            try
            {
                for (var i = 0; i < XEventSize; i += IntPtr.Size) Marshal.WriteIntPtr(e, i, IntPtr.Zero);
                Marshal.WriteInt32(e, 0, ClientMessage);
                Marshal.WriteIntPtr(e, 24, _display);
                Marshal.WriteIntPtr(e, 32, xid);
                Marshal.WriteIntPtr(e, 40, XInternAtom(_display, "_NET_WM_STATE", false));
                Marshal.WriteInt32(e, 48, 32);
                Marshal.WriteIntPtr(e, 64, XInternAtom(_display, "_NET_WM_STATE_ABOVE", false));
                Marshal.WriteIntPtr(e, 80, new IntPtr(SourcePager));
                var root = XDefaultRootWindow(_display);
                // Some WMs ignore restack requests with no sibling. Remove and add ABOVE as
                // separate messages so they reassert the topmost band without activating.
                XSendEvent(_display, root, false, SubstructureMask, e); // remove ABOVE
                Marshal.WriteIntPtr(e, 56, new IntPtr(1));             // add ABOVE
                XSendEvent(_display, root, false, SubstructureMask, e);
                XFlush(_display);
            }
            finally { Marshal.FreeHGlobal(e); }
        }
        return RestackXid(xid, IntPtr.Zero);
    }

    /// <summary>Explicit subliminal focus opt-in, after Show. Windows removes NOACTIVATE while
    /// preserving click-through; X11 override-redirect windows bypass the WM so need a direct
    /// focus request (PointerRoot on removal, CurrentTime). Headless/native Wayland return false.</summary>
    internal static bool ActivateClickThrough(Window window)
    {
        if (TryGet(window, OverlayBackend.Win32, out var hwnd))
        {
            if (!Win32Overlay.AllowFocus(window, hwnd)) return false;
            window.Activate();
            return true;
        }
        if (!TryGetXid(window, out var xid)) return false;
        lock (Gate)
        {
            if (!EnsureDisplay()) return false;
            _xErrored = false;
            XSetInputFocus(_display, xid, 1 /* RevertToPointerRoot */, 0 /* CurrentTime */);
            XSync(_display, false); // a still-unmapped/destroyed card is refused, not fatal
            return !_xErrored;
        }
    }

    /// <summary>Whole-window alpha applied by the COMPOSITOR (<c>_NET_WM_WINDOW_OPACITY</c>), the X11
    /// form of a layered window's alpha. Unlike a visual Opacity it costs the app no re-render:
    /// measured on XWayland/GLX, re-rendering the overlays every fade frame stalled the UI
    /// dispatcher ~1.7 s per flash burst. Works before Show(), so a window can map invisible.</summary>
    internal static bool SetOpacity(TopLevel window, double alpha)
    {
        if (TryGet(window, OverlayBackend.Win32, out var hwnd)) return Win32Overlay.SetOpacity(window, hwnd, alpha);
        if (!TryGetXid(window, out var xid)) return false;
        lock (Gate)
        {
            if (!EnsureDisplay()) return false;
            // Format-32 property data is an array of C longs, i.e. pointer-sized on LP64.
            var value = (IntPtr)(long)OpacityCardinal(alpha);
            XChangeProperty(_display, xid, XInternAtom(_display, "_NET_WM_WINDOW_OPACITY", false),
                (IntPtr)6 /* XA_CARDINAL */, 32, 0 /* PropModeReplace */, new[] { value }, 1);
            XFlush(_display);
            return true;
        }
    }

    /// <summary>The _NET_WM_WINDOW_OPACITY value for <paramref name="alpha"/>, floored at 1 of 2^32-1:
    /// still invisible, but never exactly 0. KWin sends no frame callbacks to an opacity-0 XWayland
    /// window, so the render thread's vsync'd swap on it waits for XWayland's 1 s fallback timer and
    /// stalls every window's frames and the UI thread 1-2 s (measured, overlay-first-frame-perf).</summary>
    internal static uint OpacityCardinal(double alpha) => Math.Max(1u, (uint)(Math.Clamp(alpha, 0, 1) * uint.MaxValue));

    /// <summary>Stacks <paramref name="window"/> immediately above <paramref name="sibling"/> -
    /// the analogue of <c>SetWindowPos(hwnd, hwndInsertAfter, SWP_NOACTIVATE)</c>, and what holds
    /// the ~15 Chaos overlay classes in their fixed internal order.
    ///
    /// <para>This is a separate concern from being above OTHER applications:
    /// <c>Window.Topmost</c> puts the whole band in the keep-above layer, and this orders the band
    /// within it.</para>
    ///
    /// <para><b>Why a client message and not <c>XConfigureWindow</c>.</b> Not because the direct
    /// call fails - it works on these windows, measured side by side in the same probe. An earlier
    /// version of this shim concluded it did not work, and that conclusion was wrong: the test read
    /// the stacking order immediately after the call, and stacking is applied by the window
    /// manager, which is a separate process. The call was fine; the test was too fast.
    ///
    /// <para>The client message is still the right choice, for reasons that outlive this machine.
    /// Stacking is the WM's to arbitrate, so a raw <c>ConfigureWindow</c> is a request the WM may
    /// apply its own policy to, and it addresses the id we hold - which stops being a child of the
    /// root window as soon as anything reparents it into a decoration frame. KWin does not reparent
    /// an undecorated XWayland window (measured: frame id == window id), but that is one compositor
    /// on one backend, and the overlays have to hold their order on X11 proper and under other
    /// window managers too. <c>_NET_RESTACK_WINDOW</c> asks the WM rather than going around it, so
    /// it holds in every one of those cases, and KWin lists it in <c>_NET_SUPPORTED</c> and honours
    /// it in both directions with either source indication.</para>
    ///
    /// <para><b>It is asynchronous.</b> The message goes to the WM, which is a separate process:
    /// <c>XSync</c> only waits for the SERVER, so a caller that reads the stacking order straight
    /// after this call can legitimately still see the old one.</para></summary>
    internal static bool RestackAbove(TopLevel window, TopLevel sibling)
    {
        if (TryGet(window, OverlayBackend.Win32, out var hwnd))
            return TryGet(sibling, OverlayBackend.Win32, out var siblingHwnd)
                && Win32Overlay.RestackAbove(hwnd, siblingHwnd);
        if (!TryGetXid(window, out var xid)) return false;
        if (!TryGetXid(sibling, out var siblingXid)) return false;
        return RestackXid(xid, siblingXid);
    }

    /// <summary>WPF OverlayService.cs:3247: insert directly below the anchor without activation,
    /// movement or resizing. Called by BrainDrainOverlay with the shared BrainDrainKeepClear.Sink ordering.
    /// On X11 it restacks the root FRAMES in server order (override-redirect pictures included), unlike
    /// <see cref="RestackBelow"/>, which reads _NET_CLIENT_LIST_STACKING for the tunnel.
    /// Unsupported backends return false; they must not pretend to have reordered anything.</summary>
    internal static bool InsertBelow(TopLevel window, TopLevel sibling)
    {
        if (TryGet(window, OverlayBackend.Win32, out var hwnd))
            return TryGet(sibling, OverlayBackend.Win32, out var after) && Win32Overlay.RestackBelow(hwnd, after);
        if (!TryGetXid(window, out var xid) || !TryGetXid(sibling, out var anchor)) return false;
        lock (Gate)
        {
            if (!EnsureDisplay()) return false;
            _xErrored = false;
            XRestackWindows(_display, new[] { Frame(anchor), Frame(xid) }, 2);
            XSync(_display, false);
            return !_xErrored;
        }
    }

    // _NET_CLIENT_LIST_STACKING is bottom-to-top. Leave an already higher game in place so
    // restoring it does not move it behind unrelated windows. Missing/partial data is not proof.
    internal static bool RestackAboveIfBelow(TopLevel window, TopLevel sibling)
    {
        if (IntPtr.Size != 8 || !TryGetXid(window, out var xid) || !TryGetXid(sibling, out var target)) return false;
        lock (Gate)
        {
            if (!EnsureDisplay()) return false;
            var root = XDefaultRootWindow(_display);
            var atom = XInternAtom(_display, "_NET_CLIENT_LIST_STACKING", false);
            if (XGetWindowProperty(_display, root, atom, 0L, 4096L, false, (IntPtr)33,
                out var type, out var format, out ulong count, out ulong remaining, out var data) != 0 || data == IntPtr.Zero) return false;
            try
            {
                if (type != (IntPtr)33 || format != 32 || remaining != 0) return false;
                var stacking = new IntPtr[(int)count];
                for (int i = 0; i < stacking.Length; i++) stacking[i] = Marshal.ReadIntPtr(data, i * IntPtr.Size);
                return RestackAboveIfBelow(stacking, xid, target, () =>
                    UsesNetRestack(SupportedAtoms(), XInternAtom(_display, "_NET_RESTACK_WINDOW", false))
                        ? RestackXid(xid, target) : ConfigureAboveXid(xid, target));
            }
            finally { XFree(data); }
        }
    }

    // xfwm4 neither lists nor handles _NET_RESTACK_WINDOW (src/events.c), but applies a sibling
    // ConfigureRequest (handleConfigureRequest -> clientConfigure -> clientRaise(c, sibling)).
    internal static bool UsesNetRestack(IReadOnlyList<IntPtr> supported, IntPtr restackAtom) =>
        supported.Contains(restackAtom);

    private static IntPtr[] SupportedAtoms()
    {
        var atom = XInternAtom(_display, "_NET_SUPPORTED", false);
        if (XGetWindowProperty(_display, XDefaultRootWindow(_display), atom, 0L, 4096L, false, (IntPtr)4 /* XA_ATOM */,
                out _, out var format, out ulong count, out _, out var data) != 0 || data == IntPtr.Zero) return [];
        try
        {
            if (format != 32) return [];
            var atoms = new IntPtr[(int)count];
            for (int i = 0; i < atoms.Length; i++) atoms[i] = Marshal.ReadIntPtr(data, i * IntPtr.Size);
            return atoms;
        }
        finally { XFree(data); }
    }

    // ICCCM 4.1.5: a reparented client restacks with a synthetic ConfigureRequest sent to the root.
    // XConfigureRequestEvent offsets from offsetof() on LP64: parent 32, window 40, above 72,
    // detail 80, value_mask 88.
    private static bool ConfigureAboveXid(IntPtr xid, IntPtr siblingXid)
    {
        lock (Gate)
        {
            if (!EnsureDisplay()) return false;
            var e = Marshal.AllocHGlobal(XEventSize);
            try
            {
                for (var i = 0; i < XEventSize; i += IntPtr.Size) Marshal.WriteIntPtr(e, i, IntPtr.Zero);
                var root = XDefaultRootWindow(_display);
                Marshal.WriteInt32(e, 0, 23);                          // ConfigureRequest
                Marshal.WriteIntPtr(e, 24, _display);
                Marshal.WriteIntPtr(e, 32, root);
                Marshal.WriteIntPtr(e, 40, xid);
                Marshal.WriteIntPtr(e, 72, siblingXid);
                Marshal.WriteInt32(e, 80, Above);
                Marshal.WriteIntPtr(e, 88, new IntPtr(0x60));          // CWSibling | CWStackMode
                XSendEvent(_display, root, false, SubstructureMask, e);
                XFlush(_display);
                return true;
            }
            finally { Marshal.FreeHGlobal(e); }
        }
    }

    internal static bool RestackAboveIfBelow(IReadOnlyList<IntPtr> stacking, IntPtr window, IntPtr sibling, Func<bool> restack)
    {
        int windowIndex = -1, siblingIndex = -1;
        for (int i = 0; i < stacking.Count; i++)
        {
            if (stacking[i] == window) windowIndex = i;
            if (stacking[i] == sibling) siblingIndex = i;
        }
        return windowIndex >= 0 && siblingIndex >= 0 && (windowIndex >= siblingIndex || restack());
    }

    // WPF ChaosTunnelService.SinkToBottom: leave run chrome above the opaque background.
    internal static bool Sink(TopLevel window)
    {
        if (TryGet(window, OverlayBackend.Win32, out var hwnd)) return Win32Overlay.Sink(hwnd);
        return TryGetXid(window, out var xid) && RestackXid(xid, IntPtr.Zero, Below);
    }

    internal static bool RestackBelow(TopLevel window, TopLevel sibling)
    {
        if (TryGet(window, OverlayBackend.Win32, out var hwnd))
            return TryGet(sibling, OverlayBackend.Win32, out var other) && Win32Overlay.RestackBelow(hwnd, other);
        if (!TryGetXid(window, out var xid) || !TryGetXid(sibling, out var target)) return false;
        lock (Gate)
        {
            if (!EnsureDisplay()) return false;
            var root = XDefaultRootWindow(_display); var atom = XInternAtom(_display, "_NET_CLIENT_LIST_STACKING", false);
            if (XGetWindowProperty(_display, root, atom, 0L, 4096L, false, (IntPtr)33, out _, out var format,
                out ulong count, out ulong remaining, out var data) != 0 || data == IntPtr.Zero) return false;
            try
            {
                if (format != 32 || remaining != 0) return false;
                int main = -1, tunnel = -1;
                for (int i = 0; i < (int)count; i++)
                {
                    var id = Marshal.ReadIntPtr(data, i * IntPtr.Size);
                    if (id == xid) main = i; if (id == target) tunnel = i;
                }
                return main >= 0 && tunnel >= 0 && (main <= tunnel || RestackXid(xid, target, Below));
            }
            finally { XFree(data); }
        }
    }

    /// <summary>Lights Down (floating): keep the dim <paramref name="window"/> under every one of
    /// <paramref name="above"/> in the WM's stacking list (<c>_NET_CLIENT_LIST_STACKING</c>, bottom to top).
    /// Wrong = the dim sat over one of them, and a restack under the lowest was asked (the WM answers
    /// asynchronously, so the next check tells); Unknown = the order cannot be read, so nobody can promise
    /// it (the caller refuses). Core <c>LightsDownStackGuard</c> decides; this only reads and asks.</summary>
    internal static ConditioningControlPanel.SuperCore.LightsDownStack StackUnder(TopLevel window, IReadOnlyList<TopLevel> above)
    {
        const ConditioningControlPanel.SuperCore.LightsDownStack unknown = ConditioningControlPanel.SuperCore.LightsDownStack.Unknown;
        if (TryGet(window, OverlayBackend.Win32, out var hwnd))
        {
            var handles = new List<IntPtr>(above.Count);
            foreach (var a in above) handles.Add(TryGet(a, OverlayBackend.Win32, out var h) ? h : IntPtr.Zero);
            return Win32Overlay.StackUnder(hwnd, handles);
        }
        if (!TryGetXid(window, out var xid)) return unknown;
        var want = new List<IntPtr>();
        foreach (var a in above) if (TryGetXid(a, out var x)) want.Add(x);
        lock (Gate)
        {
            if (!EnsureDisplay()) return unknown;
            var atom = XInternAtom(_display, "_NET_CLIENT_LIST_STACKING", false);
            if (XGetWindowProperty(_display, XDefaultRootWindow(_display), atom, 0L, 4096L, false, (IntPtr)33, out _, out var format,
                out ulong count, out ulong remaining, out var data) != 0 || data == IntPtr.Zero) return unknown;
            var list = new List<IntPtr>();
            try
            {
                if (format != 32 || remaining != 0) return unknown;
                for (int i = 0; i < (int)count; i++) list.Add(Marshal.ReadIntPtr(data, i * IntPtr.Size));
            }
            finally { XFree(data); }
            var at = new List<int>(want.Count);
            foreach (var w in want) at.Add(list.IndexOf(w));
            var order = ConditioningControlPanel.SuperCore.LightsDownStackGuard.Order(list.IndexOf(xid), at, out var lowest);
            if (order == ConditioningControlPanel.SuperCore.LightsDownStack.Wrong) RestackXid(xid, list[lowest], Below);
            return order;
        }
    }

    private static bool RestackXid(IntPtr xid, IntPtr siblingXid, int detail = Above)
    {
        lock (Gate)
        {
            if (!EnsureDisplay()) return false;

            // XEvent is a union of 24 longs and XSendEvent reads the whole thing, so the buffer
            // has to be full size even though only the client-message head is filled in. Every
            // offset below was taken from offsetof() against the real headers, not from memory -
            // a wrong one here sends a well-formed message that means something else.
            var e = Marshal.AllocHGlobal(XEventSize);
            try
            {
                FillRestackEvent(e, _display, xid, XInternAtom(_display, "_NET_RESTACK_WINDOW", false), siblingXid, detail);

                // Addressed to the ROOT window, not to ours: the WM holds SubstructureRedirect
                // there, and that is how the request reaches it.
                XSendEvent(_display, XDefaultRootWindow(_display), false, SubstructureMask, e);
                XFlush(_display);
                return true;
            }
            finally { Marshal.FreeHGlobal(e); }
        }
    }

    internal static void FillRestackEvent(IntPtr e, IntPtr display, IntPtr xid, IntPtr atom, IntPtr siblingXid, int detail)
    {
        for (var i = 0; i < XEventSize; i += IntPtr.Size) Marshal.WriteIntPtr(e, i, IntPtr.Zero);

        Marshal.WriteInt32(e, 0, ClientMessage);
        Marshal.WriteIntPtr(e, 24, display);
        Marshal.WriteIntPtr(e, 32, xid);                          // window to restack
        Marshal.WriteIntPtr(e, 40, atom);
        Marshal.WriteInt32(e, 48, 32);                            // format
        Marshal.WriteIntPtr(e, 56, new IntPtr(SourcePager));          // data.l[0] source
        Marshal.WriteIntPtr(e, 64, siblingXid);                   // data.l[1] sibling
        Marshal.WriteIntPtr(e, 72, new IntPtr(detail));               // data.l[2] detail
    }

    /// <summary>Slot above video while preserving higher windows. Native Win32/X11 only.</summary>
    internal static bool SlotAboveVideo(Window card, IReadOnlyList<Window> videos)
    {
        if (videos.Count == 0) return true;
        if (TryGet(card, OverlayBackend.Win32, out var hwnd))
        {
            var clips = new List<(IntPtr, IntPtr)>();
            foreach (var v in videos)
                if (v.IsVisible && TryGet(v, OverlayBackend.Win32, out var h))
                    clips.Add((h, Win32Overlay.MonitorFromWindow(h, 2)));
            return Win32Overlay.SlotAboveVideo(hwnd, clips);
        }
        if (!TryGetXid(card, out var xid)) return false;
        lock (Gate)
        {
            if (!EnsureDisplay()) return false;
            _xErrored = false;
            var root = XDefaultRootWindow(_display);
            var band = QueryChildren(root);
            band.Reverse(); // XQueryTree is bottom to top.
            var monitors = new List<PixelRect>();
            IntPtr Monitor(Window w)
            {
                var bounds = w.Screens.ScreenFromWindow(w)?.Bounds ?? default;
                var i = monitors.IndexOf(bounds);
                if (i < 0) { i = monitors.Count; monitors.Add(bounds); }
                return new IntPtr(i + 1);
            }
            IntPtr RootChild(IntPtr h) => RootChildOf(h, root);
            var clips = new List<(IntPtr, IntPtr)>();
            foreach (var v in videos)
                if (v.IsVisible && TryGetXid(v, out var h)) clips.Add((RootChild(h), Monitor(v)));
            if (clips.Count == 0) return true;
            var self = RootChild(xid);
            if (self == IntPtr.Zero || _xErrored) return false;
            var slot = SubliminalOverVideo.ResolveSlot(band, clips, self, Monitor(card));
            if (slot.Kind == SubliminalOverVideo.SlotKind.Keep) return true;
            if (slot.Kind == SubliminalOverVideo.SlotKind.TopOfBand) XRaiseWindow(_display, self);
            else
            {
                var changes = new StackChanges { Sibling = slot.InsertAfter, StackMode = 1 /* Below */ };
                // These override-redirect cards bypass the WM; configure their root sibling order.
                XConfigureWindow(_display, self, (1u << 5) | (1u << 6), ref changes);
            }
            XSync(_display, false);
            return !_xErrored;
        }
    }
    /// <summary>WPF OverlayService.ReassertOne PinBelowVideo (#497, #1016): put an override-redirect overlay
    /// directly below the anchor on its own screen, else below the first visible anchor. Native Win32/X11 only.</summary>
    internal static bool StackBelow(Window window, IReadOnlyList<Window> anchors)
    {
        var bounds = window.Screens.ScreenFromWindow(window)?.Bounds;
        Window? anchor = null;
        foreach (var a in anchors)
        {
            if (!a.IsVisible) continue;
            if (a.Screens.ScreenFromWindow(a)?.Bounds == bounds) { anchor = a; break; }
            anchor ??= a;
        }
        if (anchor == null) return true;
        StackBelowRequestedForTests?.Invoke(window, anchor);
        if (TryGet(window, OverlayBackend.Win32, out var hwnd))
            return TryGet(anchor, OverlayBackend.Win32, out var anchorHwnd) && Win32Overlay.StackBelow(hwnd, anchorHwnd);
        return TryGetXid(window, out var xid) && TryGetXid(anchor, out var anchorXid) && StackBelowX11(xid, anchorXid);
    }
    internal static Action<Window, Window>? StackBelowRequestedForTests; // Headless call observation only.

    /// <summary>Seat <paramref name="group"/>, keeping its own order, directly under the lowest visible window of
    /// <paramref name="above"/>. False when the platform has no such order or nothing is above: the caller raises.</summary>
    internal static bool StackGroupUnder(IReadOnlyList<Window> group, IReadOnlyList<Window> above)
    {
        List<IntPtr> Handles(IReadOnlyList<Window> windows, OverlayBackend want)
        {
            var list = new List<IntPtr>(windows.Count);
            foreach (var w in windows) if (w.IsVisible && TryGet(w, want, out var h)) list.Add(h);
            return list;
        }
        var me = Handles(group, OverlayBackend.Win32);
        if (me.Count > 0) return Win32Overlay.StackGroupUnder(me, Handles(above, OverlayBackend.Win32));
        me = Handles(group, OverlayBackend.X11);
        if (me.Count == 0) return false;
        var over = Handles(above, OverlayBackend.X11);
        if (over.Count == 0) return false;
        List<IntPtr> topDown;
        lock (Gate)
        {
            if (!EnsureDisplay()) return false;
            _xErrored = false;
            var root = XDefaultRootWindow(_display);
            topDown = QueryChildren(root);
            topDown.Reverse(); // XQueryTree is bottom to top.
            for (int i = 0; i < me.Count; i++) me[i] = RootChildOf(me[i], root);
            for (int i = 0; i < over.Count; i++) over[i] = RootChildOf(over[i], root);
            if (_xErrored) return false;
        }
        return Win32Overlay.StackGroupUnder(me, over, topDown, StackBelowX11);
    }

    // Native-handle entry point so a dedicated X11 test can drive override-redirect and managed windows.
    internal static bool StackBelowX11(IntPtr xid, IntPtr anchorXid)
    {
        lock (Gate)
        {
            if (!EnsureDisplay()) return false;
            _xErrored = false;
            var root = XDefaultRootWindow(_display);
            var (self, sibling) = (RootChildOf(xid, root), RootChildOf(anchorXid, root));
            if (self == IntPtr.Zero || sibling == IntPtr.Zero || self == sibling) return false;
            var changes = new StackChanges { Sibling = sibling, StackMode = 1 /* Below */ };
            XConfigureWindow(_display, self, (1u << 5) | (1u << 6), ref changes);
            XSync(_display, false);
            return !_xErrored;
        }
    }

    // Managed video windows can be reparented into WM frames; stack the root children. Caller holds Gate.
    private static IntPtr RootChildOf(IntPtr h, IntPtr root)
    {
        for (var i = 0; i < 32; i++)
        {
            if (XQueryTree(_display, h, out _, out var parent, out var children, out _) == 0) return IntPtr.Zero;
            if (children != IntPtr.Zero) XFree(children);
            if (parent == root) return h;
            if (parent == IntPtr.Zero || parent == h) return IntPtr.Zero;
            h = parent;
        }
        return IntPtr.Zero;
    }

    private static List<IntPtr> QueryChildren(IntPtr root)
    {
        var result = new List<IntPtr>();
        if (XQueryTree(_display, root, out _, out _, out var children, out var count) == 0) return result;
        try { for (var i = 0; i < count; i++) result.Add(Marshal.ReadIntPtr(children, i * IntPtr.Size)); }
        finally { if (children != IntPtr.Zero) XFree(children); }
        return result;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct StackChanges
    {
        public int X, Y, Width, Height, BorderWidth;
        public IntPtr Sibling;
        public int StackMode;
    }
    [DllImport(LibX11)] private static extern int XQueryTree(IntPtr display, IntPtr window,
        out IntPtr root, out IntPtr parent, out IntPtr children, out uint count);
    [DllImport(LibX11)] private static extern int XConfigureWindow(IntPtr display, IntPtr window, uint mask, ref StackChanges changes);

    /// <summary>The window's X11 id, or false when there is not one to have.
    ///
    /// <para>Gating on the descriptor rather than on the OS is what lets the call sites stay
    /// identical across heads: on Windows, under the headless backend used by the render proof,
    /// and before the window has opened, this simply returns false.</para></summary>
    private static bool TryGetXid(TopLevel window, out IntPtr xid) => TryGet(window, OverlayBackend.X11, out xid);

    private static bool TryGet(TopLevel window, OverlayBackend want, out IntPtr handle)
    {
        var h = window?.TryGetPlatformHandle();
        handle = BackendOf(h) == want ? h!.Handle : IntPtr.Zero;
        return handle != IntPtr.Zero;
    }

    /// <summary>Which backend drives a window, from its platform handle alone: "XID" is X11
    /// (this class), "HWND" is Win32 (<see cref="Win32Overlay"/>), anything else - headless,
    /// not yet opened - is neither and every entry point returns false.</summary>
    internal static OverlayBackend BackendOf(IPlatformHandle? handle)
        => handle is null || handle.Handle == IntPtr.Zero ? OverlayBackend.None : handle.HandleDescriptor switch
        {
            "XID" => OverlayBackend.X11,
            "HWND" => OverlayBackend.Win32,
            _ => OverlayBackend.None,
        };

    private static bool EnsureDisplay()
    {
        if (_initialised) return _usable;
        _initialised = true;

        try
        {
            _display = XOpenDisplay(IntPtr.Zero);
            if (_display == IntPtr.Zero)
            {
                Log.Debug("X11Overlay: no X display; click-through and restacking are no-ops");
                return _usable = false;
            }

            XSetErrorHandler(ErrorHandler);

            // Per-connection negotiation. Skipping this is the silent failure: the server drops
            // the shape requests and the overlay stays clickable with nothing logged anywhere.
            if (XFixesQueryExtension(_display, out _, out _) == 0)
            {
                Log.Warning("X11Overlay: the X server has no XFixes; overlays cannot be click-through");
                return _usable = false;
            }

            return _usable = true;
        }
        catch (DllNotFoundException e)
        {
            Log.Debug(e, "X11Overlay: libX11/libXfixes not present; overlay window control is a no-op");
            return _usable = false;
        }
    }

    // Set by OnXError; SetOverrideRedirect clears it before its request and reads it after XSync.
    private static volatile bool _xErrored;

    private static int OnXError(IntPtr display, IntPtr errorEvent)
    {
        _xErrored = true;
        // Xlib's default handler exits the process. An overlay destroyed between reading its
        // handle and the call above is normal churn, not a reason to take the app down.
        Log.Debug("X11Overlay: X error on the overlay display, ignored");
        return 0;
    }
}
