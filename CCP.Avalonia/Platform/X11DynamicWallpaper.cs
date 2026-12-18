using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.WallpaperEngine;
using Serilog;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// Studio > Wallpaper > Dynamic on Linux: WPF's moving collage (same build, same timing, same cross-fade, from
/// <see cref="DynamicWallpaperBase{TFrame}"/>) drawn into one X11 window per monitor typed
/// <c>_NET_WM_WINDOW_TYPE_DESKTOP</c> and kept below every other window on every workspace. Window managers that follow
/// the EWMH desktop type (Mutter on GNOME and its forks, KWin, xfwm4, Muffin on Cinnamon, Marco on MATE) put it in the
/// desktop layer, where WPF puts its DirectComposition visual. Frames are Skia images drawn on the CPU and pushed with
/// XPutImage. A Wayland session without XWayland has no such window type for a client: Dynamic reports unavailable
/// there and Static stands in, as WPF does on a PC whose GPU refuses it.
/// </summary>
internal sealed class X11DynamicWallpaper : DynamicWallpaperBase<SKImage>
{
    private IntPtr _display;
    private int _screen;
    private nuint _root;
    private readonly List<Surface> _surfaces = new();
    private volatile bool _exit;
    private nuint _atomState, _atomFullscreen, _atomMaxV, _atomMaxH, _atomActive;

    /// <summary>CPU frame budget on X11 (smaller than Windows GPU VRAM cap so multi-monitor software frames stay bounded).</summary>
    internal const long CpuFrameBudgetBytes = 128L * 1024 * 1024;
    /// <summary>30 Hz render cap for CPU Skia + XPutImage on real X11 sessions.</summary>
    internal const int X11TickIntervalMs = 33;
    private const int CoveredSleepMs = 100;

    public X11DynamicWallpaper(WallpaperHost host) : base(host, CpuFrameBudgetBytes)
    {
        if (!SessionHasX11())
        {
            MarkUnavailable();   // known before the first start, so the page says so at once
            Log.Information("[DynamicWallpaper] X11 desktop window disabled on non-X11 session (WAYLAND_DISPLAY={Wayland}, XDG_SESSION_TYPE={SessionType}); Static wallpaper will be used",
                Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") ?? "",
                Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") ?? "");
        }
    }

    protected override string Backend => "X11 desktop window";
    protected override int TickIntervalMs => X11TickIntervalMs;

    /// <summary>The session can host a desktop-type X11 window: a real X11 session, not Wayland/XWayland.
    /// Under Wayland (KDE Plasma 6, GNOME, etc.), XWayland desktop windows sit hidden behind the shell while still
    /// burning CPU/RAM, and wlr-layer-shell covers KDE desktop icons, so Wayland sessions fall back to Static.</summary>
    internal static bool SessionHasX11(Func<string, string?>? getEnv = null)
    {
        getEnv ??= Environment.GetEnvironmentVariable;
        if (!string.IsNullOrEmpty(getEnv("WAYLAND_DISPLAY"))) return false;
        if (string.Equals(getEnv("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase)) return false;
        return !string.IsNullOrEmpty(getEnv("DISPLAY"));
    }

    protected override bool InitDevice()
    {
        if (!SessionHasX11())
        {
            Log.Warning("[DynamicWallpaper] Skipping X11 desktop window: session is Wayland or DISPLAY is unset");
            return false;
        }
        try
        {
            _display = XOpenDisplay(null);
            if (_display == IntPtr.Zero) { Log.Warning("[DynamicWallpaper] XOpenDisplay failed"); return false; }
            _screen = XDefaultScreen(_display);
            _root = XRootWindow(_display, _screen);
            _atomState = XInternAtom(_display, "_NET_WM_STATE", false);
            _atomFullscreen = XInternAtom(_display, "_NET_WM_STATE_FULLSCREEN", false);
            _atomMaxV = XInternAtom(_display, "_NET_WM_STATE_MAXIMIZED_VERT", false);
            _atomMaxH = XInternAtom(_display, "_NET_WM_STATE_MAXIMIZED_HORZ", false);
            _atomActive = XInternAtom(_display, "_NET_ACTIVE_WINDOW", false);
            return true;
        }
        catch (DllNotFoundException ex)
        {
            Log.Warning("[DynamicWallpaper] libX11 is missing: {Error}", ex.Message);
            return false;
        }
    }

    protected override bool PrepareDesktop() => _display != IntPtr.Zero && _root != 0;

    protected override SKImage UploadFrame(SKSurface surface, int w, int h) => surface.Snapshot();

    protected override void ReleaseDevice()
    {
        if (_display != IntPtr.Zero) { XCloseDisplay(_display); _display = IntPtr.Zero; }
    }

    protected override void RunLoop()
    {
        _exit = false;
        long nextSlow = 0;
        var ev = Marshal.AllocHGlobal(256);   // XEvent is a 192-byte union
        try
        {
            while (!_exit && Active)
            {
                long tickStart = Environment.TickCount64;
                while (_display != IntPtr.Zero && XPending(_display) > 0)
                {
                    XNextEvent(_display, ev);
                    int type = Marshal.ReadInt32(ev);
                    if (type == Expose) MarkAllDirty();
                }
                RenderTick();
                long now = Environment.TickCount64;
                if (now >= nextSlow) { UpdateDesktopState(); nextSlow = now + 1000; }
                bool allCovered = _surfaces.Count > 0 && _surfaces.All(s => s.Covered);
                int targetMs = allCovered ? CoveredSleepMs : TickIntervalMs;
                int sleepMs = Math.Max(1, targetMs - (int)(Environment.TickCount64 - tickStart));
                Thread.Sleep(sleepMs);
            }
        }
        finally { Marshal.FreeHGlobal(ev); }
    }

    protected override void RequestThreadExit() => _exit = true;

    protected override bool HasSurfaces => _surfaces.Count > 0;

    protected override void MarkAllDirty()
    {
        foreach (var s in _surfaces) s.NeedsDraw = true;
    }

    /// <summary>One desktop-type window per monitor, below everything, on every workspace, never taking focus.</summary>
    protected override bool CreateSurfaces()
    {
        var monitors = Monitors;
        if (monitors.Count == 0) monitors = new[] { (0, 0, XDisplayWidth(_display, _screen), XDisplayHeight(_display, _screen)) };
        var visual = XDefaultVisual(_display, _screen);
        int depth = XDefaultDepth(_display, _screen);
        var type = XInternAtom(_display, "_NET_WM_WINDOW_TYPE", false);
        var desktop = XInternAtom(_display, "_NET_WM_WINDOW_TYPE_DESKTOP", false);
        var atom = XInternAtom(_display, "ATOM", false);
        var cardinal = XInternAtom(_display, "CARDINAL", false);
        var states = new[] { "_NET_WM_STATE_BELOW", "_NET_WM_STATE_STICKY", "_NET_WM_STATE_SKIP_TASKBAR", "_NET_WM_STATE_SKIP_PAGER" }
            .Select(n => XInternAtom(_display, n, false)).ToArray();
        var allDesktops = XInternAtom(_display, "_NET_WM_DESKTOP", false);

        foreach (var (x, y, w, h) in monitors)
        {
            var s = new Surface { X = x, Y = y, Width = Math.Max(16, w), Height = Math.Max(16, h) };
            s.Window = XCreateSimpleWindow(_display, _root, s.X, s.Y, (uint)s.Width, (uint)s.Height, 0, 0, 0);
            if (s.Window == 0) continue;
            _surfaces.Add(s);
            XStoreName(_display, s.Window, "CCP wallpaper");
            SetAtoms(s.Window, type, atom, new[] { desktop });
            SetAtoms(s.Window, _atomState, atom, states);
            SetAtoms(s.Window, allDesktops, cardinal, new[] { (nuint)0xFFFFFFFF });
            var hints = new XWMHints { flags = (nint)InputHint, input = 0 };
            XSetWMHints(_display, s.Window, ref hints);
            XSelectInput(_display, s.Window, (nint)(ExposureMask | StructureNotifyMask));
            XMapWindow(_display, s.Window);
            XMoveResizeWindow(_display, s.Window, s.X, s.Y, (uint)s.Width, (uint)s.Height);   // some WMs ignore the create position
            XLowerWindow(_display, s.Window);

            s.Gc = XCreateGC(_display, s.Window, 0, IntPtr.Zero);
            s.Pixels = Marshal.AllocHGlobal(s.Width * s.Height * 4);
            s.Image = XCreateImage(_display, visual, (uint)depth, ZPixmap, 0, s.Pixels, (uint)s.Width, (uint)s.Height, 32, s.Width * 4);
            s.Canvas = SKSurface.Create(new SKImageInfo(s.Width, s.Height, SKColorType.Bgra8888, SKAlphaType.Premul), s.Pixels, s.Width * 4);
        }
        XFlush(_display);
        Log.Information("[DynamicWallpaper] Desktop windows on {Count} monitor(s) (X11 depth {Depth})", _surfaces.Count, depth);
        return _surfaces.Any(s => s.Image != IntPtr.Zero && s.Canvas != null);
    }

    private void SetAtoms(nuint window, nuint property, nuint type, nuint[] values)
        => XChangeProperty(_display, window, property, type, 32, PropModeReplace, values, values.Length);

    protected override bool DrawSurfaces(DynamicCollageSet<SKImage> c, DynamicCollageSet<SKImage>? outgoing, float fade, bool dirty)
    {
        bool anyDrawn = false;
        foreach (var s in _surfaces)
        {
            if (s.Canvas == null || s.Image == IntPtr.Zero) continue;
            var mine = c.For(s.X, s.Y, s.Width, s.Height);
            if (mine == null) continue;
            if (fade < 1f || mine.Dirty) s.NeedsDraw = true;
            if (!s.NeedsDraw || s.Covered) continue;
            var canvas = s.Canvas.Canvas;
            canvas.Clear(SKColors.Black);
            var old = outgoing?.For(s.X, s.Y, s.Width, s.Height);
            if (old != null) DynamicSkiaDraw.Draw(canvas, old, s.Width, s.Height, 1f, 1f);
            DynamicSkiaDraw.Draw(canvas, mine, s.Width, s.Height, old != null ? fade : 1f, fade);
            canvas.Flush();
            XPutImage(_display, s.Window, s.Gc, s.Image, 0, 0, 0, 0, (uint)s.Width, (uint)s.Height);
            s.NeedsDraw = false;
            anyDrawn = true;
        }
        if (anyDrawn) XFlush(_display);
        return true;
    }

    /// <summary>Once a second: a fullscreen or maximised active window hides its monitor (draw nothing there), and on
    /// battery the gifs hold still. WPF UpdateDesktopState through EWMH.</summary>
    protected override void UpdateDesktopState()
    {
        try
        {
            HoldStill = OnBattery();
            var active = ReadWindowProperty(_root, _atomActive).FirstOrDefault();
            XWindowAttributes attrs = default;
            bool any = active != 0 && XGetWindowAttributes(_display, active, out attrs) != 0;
            int left = 0, top = 0, right = 0, bottom = 0;
            bool zoomed = false;
            if (any)
            {
                XTranslateCoordinates(_display, active, _root, 0, 0, out left, out top, out _);
                right = left + attrs.width;
                bottom = top + attrs.height;
                var state = ReadWindowProperty(active, _atomState);
                zoomed = state.Contains(_atomFullscreen) || (state.Contains(_atomMaxV) && state.Contains(_atomMaxH));
            }
            foreach (var s in _surfaces)
            {
                int cx = (left + right) / 2, cy = (top + bottom) / 2;
                bool onThis = any && cx >= s.X && cx < s.X + s.Width && cy >= s.Y && cy < s.Y + s.Height;
                bool covered = any && DynamicFrameBudget.Covers(left, top, right, bottom, zoomed && onThis, s.X, s.Y, s.Width, s.Height);
                if (s.Covered && !covered) s.NeedsDraw = true;
                s.Covered = covered;
            }
        }
        catch (Exception ex) { Diag.Swallowed(ex, "dynamic desktop state"); }
    }

    /// <summary>On battery: a Mains supply reports offline while a battery is present (/sys/class/power_supply).</summary>
    internal static bool OnBattery(string root = "/sys/class/power_supply")
    {
        try
        {
            if (!Directory.Exists(root)) return false;
            bool battery = false, mainsOffline = false;
            foreach (var dir in Directory.GetDirectories(root))
            {
                var type = File.Exists(Path.Combine(dir, "type")) ? File.ReadAllText(Path.Combine(dir, "type")).Trim() : "";
                if (type == "Battery") battery = true;
                if (type == "Mains" && File.Exists(Path.Combine(dir, "online")) && File.ReadAllText(Path.Combine(dir, "online")).Trim() == "0")
                    mainsOffline = true;
            }
            return battery && mainsOffline;
        }
        catch { return false; }
    }

    private nuint[] ReadWindowProperty(nuint window, nuint property)
    {
        if (XGetWindowProperty(_display, window, property, 0, 64, false, AnyPropertyType,
                out _, out int format, out nuint count, out _, out var data) != 0 || data == IntPtr.Zero)
            return Array.Empty<nuint>();
        try
        {
            if (format != 32 || count == 0) return Array.Empty<nuint>();
            var result = new nuint[(int)count];
            for (int i = 0; i < result.Length; i++) result[i] = (nuint)Marshal.ReadIntPtr(data, i * IntPtr.Size);
            return result;
        }
        finally { XFree(data); }
    }

    protected override void DestroySurfaces()
    {
        foreach (var s in _surfaces)
        {
            s.Canvas?.Dispose();
            if (s.Image != IntPtr.Zero) XFree(s.Image);   // the struct only; the pixels are ours
            if (s.Pixels != IntPtr.Zero) Marshal.FreeHGlobal(s.Pixels);
            if (s.Gc != IntPtr.Zero && _display != IntPtr.Zero) XFreeGC(_display, s.Gc);
            if (s.Window != 0 && _display != IntPtr.Zero) XDestroyWindow(_display, s.Window);
        }
        _surfaces.Clear();
        if (_display != IntPtr.Zero) XFlush(_display);
    }

    private sealed class Surface
    {
        public nuint Window;
        public IntPtr Gc, Image, Pixels;
        public SKSurface? Canvas;
        public int X, Y, Width, Height;
        public bool NeedsDraw, Covered;
    }

    // ================================================================ Xlib

    private const int Expose = 12, ZPixmap = 2, PropModeReplace = 0;
    private const long ExposureMask = 1L << 15, StructureNotifyMask = 1L << 17, InputHint = 1;
    private const nuint AnyPropertyType = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct XWMHints
    {
        public nint flags;
        public int input, initial_state;
        public nuint icon_pixmap, icon_window;
        public int icon_x, icon_y;
        public nuint icon_mask, window_group;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XWindowAttributes
    {
        public int x, y, width, height, border_width, depth;
        public IntPtr visual;
        public nuint root;
        public int @class, bit_gravity, win_gravity, backing_store;
        public nuint backing_planes, backing_pixel;
        public int save_under;
        public nuint colormap;
        public int map_installed, map_state;
        public nint all_event_masks, your_event_mask, do_not_propagate_mask;
        public int override_redirect;
        public IntPtr screen;
    }

    private const string X11 = "libX11.so.6";
    [DllImport(X11)] private static extern IntPtr XOpenDisplay(string? name);
    [DllImport(X11)] private static extern int XCloseDisplay(IntPtr display);
    [DllImport(X11)] private static extern int XDefaultScreen(IntPtr display);
    [DllImport(X11)] private static extern nuint XRootWindow(IntPtr display, int screen);
    [DllImport(X11)] private static extern IntPtr XDefaultVisual(IntPtr display, int screen);
    [DllImport(X11)] private static extern int XDefaultDepth(IntPtr display, int screen);
    [DllImport(X11)] private static extern int XDisplayWidth(IntPtr display, int screen);
    [DllImport(X11)] private static extern int XDisplayHeight(IntPtr display, int screen);
    [DllImport(X11)] private static extern nuint XInternAtom(IntPtr display, string name, bool onlyIfExists);
    [DllImport(X11)] private static extern nuint XCreateSimpleWindow(IntPtr display, nuint parent, int x, int y, uint w, uint h, uint border, nuint borderPixel, nuint background);
    [DllImport(X11)] private static extern int XStoreName(IntPtr display, nuint window, string name);
    [DllImport(X11)] private static extern int XChangeProperty(IntPtr display, nuint window, nuint property, nuint type, int format, int mode, nuint[] data, int count);
    [DllImport(X11)] private static extern int XSetWMHints(IntPtr display, nuint window, ref XWMHints hints);
    [DllImport(X11)] private static extern int XSelectInput(IntPtr display, nuint window, nint mask);
    [DllImport(X11)] private static extern int XMapWindow(IntPtr display, nuint window);
    [DllImport(X11)] private static extern int XLowerWindow(IntPtr display, nuint window);
    [DllImport(X11)] private static extern int XMoveResizeWindow(IntPtr display, nuint window, int x, int y, uint w, uint h);
    [DllImport(X11)] private static extern int XDestroyWindow(IntPtr display, nuint window);
    [DllImport(X11)] private static extern IntPtr XCreateGC(IntPtr display, nuint drawable, nuint mask, IntPtr values);
    [DllImport(X11)] private static extern int XFreeGC(IntPtr display, IntPtr gc);
    [DllImport(X11)] private static extern IntPtr XCreateImage(IntPtr display, IntPtr visual, uint depth, int format, int offset, IntPtr data, uint w, uint h, int pad, int bytesPerLine);
    [DllImport(X11)] private static extern int XPutImage(IntPtr display, nuint drawable, IntPtr gc, IntPtr image, int sx, int sy, int dx, int dy, uint w, uint h);
    [DllImport(X11)] private static extern int XFlush(IntPtr display);
    [DllImport(X11)] private static extern int XPending(IntPtr display);
    [DllImport(X11)] private static extern int XNextEvent(IntPtr display, IntPtr ev);
    [DllImport(X11)] private static extern int XFree(IntPtr data);
    [DllImport(X11)] private static extern int XGetWindowAttributes(IntPtr display, nuint window, out XWindowAttributes attributes);
    [DllImport(X11)] private static extern bool XTranslateCoordinates(IntPtr display, nuint src, nuint dest, int x, int y, out int dx, out int dy, out nuint child);
    [DllImport(X11)]
    private static extern int XGetWindowProperty(IntPtr display, nuint window, nuint property, nint offset, nint length, bool delete, nuint reqType,
        out nuint actualType, out int actualFormat, out nuint items, out nuint bytesAfter, out IntPtr data);
}

/// <summary>The Skia draw of a built collage (WPF DrawCollage with an SKCanvas in place of the Direct2D context):
/// cover-fits a collage planned for another size, never stretches (#1544). Compiled on the head so it binds to the
/// head's SkiaSharp.</summary>
internal static class DynamicSkiaDraw
{
    private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear, SKMipmapMode.None);

    public static void Draw(SKCanvas canvas, DynamicCollage<SKImage> c, int monW, int monH, float baseOpacity, float layerOpacity)
    {
        var (k, ox, oy) = DynamicFrameBudget.CoverFit(monW, monH, c.RefW, c.RefH);
        var monitor = SKMatrix.CreateScaleTranslation(k, k, ox, oy);
        using var paint = new SKPaint { IsAntialias = true };
        canvas.Save();
        canvas.SetMatrix(monitor);
        if (c.Base != null)
        {
            paint.Color = SKColors.White.WithAlpha(ToByte(baseOpacity));
            canvas.DrawImage(c.Base, 0, 0, Sampling, paint);
        }
        paint.Color = SKColors.White.WithAlpha(ToByte(layerOpacity));
        foreach (var t in c.Tiles)
        {
            if (t.Frames.Count == 0) continue;
            var m = SKMatrix.CreateTranslation(-t.BakeW / 2f, -t.BakeH / 2f)
                .PostConcat(SKMatrix.CreateScale(t.ScaleX, t.ScaleY))
                .PostConcat(SKMatrix.CreateRotation(t.AngleRad))
                .PostConcat(SKMatrix.CreateTranslation(t.Cx, t.Cy))
                .PostConcat(monitor);
            canvas.SetMatrix(m);
            canvas.DrawImage(t.Frames[t.Cur], 0, 0, Sampling, paint);
        }
        canvas.SetMatrix(monitor);
        if (c.Overlay != null) canvas.DrawImage(c.Overlay, 0, 0, Sampling, paint);
        canvas.Restore();
    }

    private static byte ToByte(float opacity) => (byte)Math.Clamp((int)Math.Round(opacity * 255f), 0, 255);
}
