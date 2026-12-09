using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using Xunit;

namespace CCP.Avalonia.Tests;

// Lane k1: the Linux Brain Drain frame source. WPF 7.4.5 blurs a GDI shrink of the desktop on every machine
// (Services/Compositor/BrainDrainCapturePump.cs); this head composes the same small frame from X (or the ScreenCast
// portal on Wayland) with its own overlays left out, as the layered windows a plain SRCCOPY never reads.
public sealed class DesktopFramesTests
{
    // ---- the pure rules ----

    [Theory]
    [InlineData(true, "wayland", "wayland-0", ":0", (int)FrameSession.Windows)]
    [InlineData(false, "x11", null, ":0", (int)FrameSession.X11)]
    [InlineData(false, null, null, ":1", (int)FrameSession.X11)]
    [InlineData(false, "wayland", null, ":0", (int)FrameSession.Wayland)]
    [InlineData(false, "Wayland", "wayland-0", ":0", (int)FrameSession.Wayland)]
    [InlineData(false, null, "wayland-0", ":0", (int)FrameSession.Wayland)]
    [InlineData(false, "x11", "wayland-0", ":0", (int)FrameSession.X11)]      // a nested X session with a stray WAYLAND_DISPLAY
    [InlineData(false, "tty", null, null, (int)FrameSession.None)]
    [InlineData(false, null, null, "", (int)FrameSession.None)]
    public void The_session_picks_the_frame_source(bool windows, string? type, string? wayland, string? display, int expected)
        => Assert.Equal((FrameSession)expected, DesktopFrameRules.Classify(windows, type, wayland, display));

    [Theory]
    [InlineData(false, true, true, "ccp-overlay", false)]   // any other app's window always stays in
    [InlineData(true, true, false, null, true)]             // our override-redirect overlays (the drain host, the show stage)
    [InlineData(true, false, true, null, true)]             // our keep-above windows (EMI, a Topmost host)
    [InlineData(true, false, false, "ccp-overlay", true)]   // our tagged overlay windows
    [InlineData(true, false, false, "CCP.Avalonia", false)] // the panel stays in the picture, as on WPF
    public void Only_our_overlays_leave_the_frame(bool own, bool overrideRedirect, bool keepAbove, string? wmClass, bool leftOut)
        => Assert.Equal(leftOut, DesktopFrameRules.LeaveOut(own, overrideRedirect, keepAbove, wmClass));

    [Fact]
    public void The_small_frame_is_the_windows_pump_size()
    {
        Assert.Equal((480, 270), DesktopFrameRules.SmallSize(1920, 1080, 4));
        Assert.Equal((640, 360), DesktopFrameRules.SmallSize(2560, 1440, 4));
        Assert.Equal((340, 192), DesktopFrameRules.SmallSize(1366, 768, 4));   // even sizes, as WPF CreateSlot
        Assert.Equal((2, 2), DesktopFrameRules.SmallSize(3, 3, 4));
        Assert.Equal((8, 6), DesktopFrameRules.SmallSize(8, 6, 0));
    }

    [Fact]
    public void A_window_covers_whole_small_pixels_clipped_to_the_frame()
    {
        Assert.Equal((25, 12, 26, 14), DesktopFrameRules.SmallRect(100, 50, 101, 53, 4, 480, 270));
        Assert.Equal((0, 0, 3, 2), DesktopFrameRules.SmallRect(-10, -5, 20, 12, 4, 480, 270));   // off the left and top
        Assert.Equal((470, 260, 10, 10), DesktopFrameRules.SmallRect(1880, 1040, 400, 400, 4, 480, 270));
        Assert.Equal(0, DesktopFrameRules.SmallRect(2000, 0, 10, 10, 4, 480, 270).Width);
        Assert.True(DesktopFrameRules.Intersects(-10, -10, 20, 20, 1920, 1080));
        Assert.False(DesktopFrameRules.Intersects(1920, 0, 20, 20, 1920, 1080));
        Assert.False(DesktopFrameRules.Intersects(0, 0, 0, 20, 1920, 1080));
    }

    [Fact]
    public void A_shaped_window_is_clipped_to_its_shape()
    {
        Assert.True(DesktopFrameRules.IsWholeWindow(new[] { (0, 0, 300, 200) }, 300, 200));
        Assert.False(DesktopFrameRules.IsWholeWindow(new[] { (0, 0, 150, 200), (150, 20, 150, 160) }, 300, 200));
        Assert.False(DesktopFrameRules.IsWholeWindow(new[] { (10, 10, 280, 180) }, 300, 200));
        var small = DesktopFrameRules.ShrinkShape(new[] { (0, 0, 8, 8), (5000, 0, 8, 8), (8, 8, 1, 1) }, 100, 40, 4, 480, 270);
        Assert.Equal(new[] { (25, 10, 2, 2), (27, 12, 1, 1) }, small);
    }

    [Fact]
    public void The_render_shrink_maps_small_pixels_to_their_source_block()
    {
        Assert.Equal(new[] { 4 << 16, 0, -100 << 16, 0, 4 << 16, 7 << 16, 0, 0, 1 << 16 }, DesktopFrameRules.ShrinkTransform(4, -100, 7));
        var k = DesktopFrameRules.BoxKernel(4);
        Assert.Equal(18, k.Length);
        Assert.Equal(4 << 16, k[0]);
        Assert.Equal(4 << 16, k[1]);
        Assert.All(k[2..], w => Assert.Equal(4096, w));   // 16 taps that sum to 1.0 in 16.16
    }

    [Fact]
    public void Unblend_takes_our_host_back_out_of_a_portal_frame()
    {
        // The screen showed a = 0.6 of our blurred frame over the desktop: s = 0.6 * o + 0.4 * d.
        byte[] desktop = { 10, 200, 90, 255 }, overlay = { 240, 20, 128, 255 };
        var screen = new byte[4];
        for (int c = 0; c < 3; c++) screen[c] = (byte)Math.Round(0.6 * overlay[c] + 0.4 * desktop[c]);
        Assert.True(DesktopFrameRules.Unblend(screen, overlay, 0.6, 4));
        for (int c = 0; c < 3; c++) Assert.InRange(screen[c], desktop[c] - 3, desktop[c] + 3);

        var untouched = new byte[] { 1, 2, 3, 255 };
        Assert.True(DesktopFrameRules.Unblend(untouched, null, 0.6, 4));          // nothing drawn yet
        Assert.Equal(new byte[] { 1, 2, 3, 255 }, untouched);
        Assert.False(DesktopFrameRules.Unblend(untouched, overlay, 0.98, 4));     // the host covers the desktop: keep the last
    }

    [Fact]
    public void Shrink_averages_each_block_and_orders_the_channels()
    {
        // 4x2 BGRx source, two 2x2 blocks: left all (10, 20, 30), right half (0, 0, 0) and half (200, 100, 40).
        var src = new byte[]
        {
            10, 20, 30, 0,  10, 20, 30, 0,  0, 0, 0, 0,    200, 100, 40, 0,
            10, 20, 30, 0,  10, 20, 30, 0,  200, 100, 40, 0,  0, 0, 0, 0,
        };
        var dst = new byte[8];
        DesktopFrameRules.Shrink(src, 4, 2, 16, rgbOrder: false, dst, 2, 1);
        Assert.Equal(new byte[] { 10, 20, 30, 255, 100, 50, 20, 255 }, dst);
        DesktopFrameRules.Shrink(src, 4, 2, 16, rgbOrder: true, dst, 2, 1);   // an RGBx stream comes out BGRA
        Assert.Equal(new byte[] { 30, 20, 10, 255, 20, 50, 100, 255 }, dst);
    }

    // ---- the wiring: Brain Drain, Undertow and the toast follow the frame source ----

    private sealed class FakeSource : IDesktopFrameSource
    {
        public int Calls;
        public PixelRect LastMonitor;
        public int LastDownscale;
        public string Name => "fake";
        public BrainDrainCapturePump.Frame? Capture(PixelRect monitor, int downscale)
        {
            Interlocked.Increment(ref Calls);
            LastMonitor = monitor; LastDownscale = downscale;
            var (w, h) = DesktopFrameRules.SmallSize(monitor.Width, monitor.Height, downscale);
            var px = new byte[w * h * 4];
            for (int i = 0; i < px.Length; i += 4) { px[i] = 200; px[i + 3] = 255; }
            return new BrainDrainCapturePump.Frame(w, h, px, null);
        }
    }

    private static void WithLinux(IDesktopFrameSource? source, bool seeThrough, Action<FrameSession[]> body)
    {
        var (onWindows, factory, getEnv, see) = (DesktopFrames.OnWindows, DesktopFrames.Factory, DesktopFrames.GetEnv, DesktopFrames.SeeThrough);
        var asked = new FrameSession[1];
        try
        {
            DesktopFrames.Reset();
            DesktopFrames.OnWindows = () => false;
            DesktopFrames.GetEnv = n => n switch { "DISPLAY" => ":5", "XDG_SESSION_TYPE" => "x11", _ => null };
            DesktopFrames.Factory = s => { asked[0] = s; return source; };
            DesktopFrames.SeeThrough = () => seeThrough;
            body(asked);
        }
        finally
        {
            (DesktopFrames.OnWindows, DesktopFrames.Factory, DesktopFrames.GetEnv, DesktopFrames.SeeThrough) = (onWindows, factory, getEnv, see);
            DesktopFrames.Reset();
        }
    }

    [Fact]
    public void A_linux_frame_source_lights_the_drain_and_feeds_its_pump()
    {
        var fake = new FakeSource();
        WithLinux(fake, seeThrough: true, asked =>
        {
            Assert.True(DesktopFrames.Available);
            Assert.Equal(FrameSession.X11, asked[0]);
            Assert.True(BrainDrainOverlay.FramesAvailable());
            Assert.True(BrainDrainOverlay.CanUseDesktopBlur());   // no "capture failed" toast where frames exist
            Assert.True(BrainDrainOverlay.Capture(null!, 0x11));  // no exclusion call on X: never a refusal
            Assert.True(UndertowOverlay.HostedHere);              // the Undertow star, gold box and weekly try

            var monitor = new PixelRect(1920, 0, 2560, 1440);
            var pump = BrainDrainOverlay.CreatePump(monitor, TimeSpan.FromMilliseconds(10));
            Assert.NotNull(pump);
            try
            {
                Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref fake.Calls) > 0, TimeSpan.FromSeconds(5)));
                Assert.Equal(monitor, fake.LastMonitor);
                Assert.Equal(4, fake.LastDownscale);              // the Windows pump's 1/4
            }
            finally { pump!.Shutdown(); }
        });
    }

    [Fact]
    public void Without_a_compositor_the_drain_shows_but_undertow_is_not_hosted()
    {
        WithLinux(new FakeSource(), seeThrough: false, _ =>
        {
            Assert.True(BrainDrainOverlay.FramesAvailable());
            Assert.False(UndertowOverlay.HostedHere);   // a lens cut in an opaque host would show black
            var blur = UndertowOverlay.BlurShowing;
            Assert.False(UndertowOverlay.HostedHere && blur());
        });
    }

    [Fact]
    public void A_desktop_with_no_frames_falls_back_to_kwin_and_hosts_no_undertow()
    {
        WithLinux(null, seeThrough: true, _ =>
        {
            Assert.False(DesktopFrames.Available);
            Assert.False(BrainDrainOverlay.FramesAvailable());
            Assert.Null(BrainDrainOverlay.CreatePump(new PixelRect(0, 0, 800, 600), TimeSpan.FromMilliseconds(30)));
            Assert.False(UndertowOverlay.HostedHere);
        });
    }

    [Fact]
    public void The_source_is_probed_once_and_a_throwing_probe_means_none()
    {
        int probes = 0;
        WithLinux(null, seeThrough: true, _ =>
        {
            DesktopFrames.Factory = _ => { probes++; throw new DllNotFoundException("libXcomposite.so.1"); };
            Assert.False(DesktopFrames.Available);
            Assert.False(DesktopFrames.Available);
            Assert.Equal(1, probes);
        });
    }

    // ---- the X11 composer against a disposable X server (CI: xvfb-run; never the developer's desktop) ----

    private const string X11 = "libX11.so.6";
    [DllImport(X11)] private static extern IntPtr XOpenDisplay(IntPtr name);
    [DllImport(X11)] private static extern int XCloseDisplay(IntPtr d);
    [DllImport(X11)] private static extern IntPtr XDefaultRootWindow(IntPtr d);
    [DllImport(X11)] private static extern int XDisplayWidth(IntPtr d, int screen);
    [DllImport(X11)] private static extern int XDisplayHeight(IntPtr d, int screen);
    [DllImport(X11)] private static extern int XDefaultDepth(IntPtr d, int screen);
    [DllImport(X11)] private static extern IntPtr XCreateSimpleWindow(IntPtr d, IntPtr parent, int x, int y, uint w, uint h, uint bw, ulong border, ulong bg);
    [DllImport(X11)] private static extern int XChangeWindowAttributes(IntPtr d, IntPtr w, ulong mask, IntPtr attrs);
    [DllImport(X11)] private static extern int XMapRaised(IntPtr d, IntPtr w);
    [DllImport(X11)] private static extern int XDestroyWindow(IntPtr d, IntPtr w);
    [DllImport(X11)] private static extern int XSync(IntPtr d, bool discard);
    [DllImport(X11)] private static extern IntPtr XInternAtom(IntPtr d, string name, bool onlyIfExists);
    [DllImport(X11)] private static extern int XChangeProperty(IntPtr d, IntPtr w, IntPtr prop, IntPtr type, int format, int mode, long[] data, int n);
    [DllImport(X11)] private static extern int XChangeProperty(IntPtr d, IntPtr w, IntPtr prop, IntPtr type, int format, int mode, byte[] data, int n);

    [Fact]
    public void The_x11_composer_leaves_our_overlays_out_and_keeps_everything_else()
    {
        var displayName = Environment.GetEnvironmentVariable("CCP_TEST_X11_DISPLAY");
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(displayName) || displayName != Environment.GetEnvironmentVariable("DISPLAY"))
            Assert.Skip("Set CCP_TEST_X11_DISPLAY and DISPLAY to an isolated X11 server");

        var d = XOpenDisplay(IntPtr.Zero);
        Assert.NotEqual(IntPtr.Zero, d);
        if (XDefaultDepth(d, 0) < 24) { XCloseDisplay(d); Assert.Skip("The X server needs a 24-bit screen (xvfb-run -s '-screen 0 1280x720x24')"); }
        int sw = XDisplayWidth(d, 0), sh = XDisplayHeight(d, 0);
        var root = XDefaultRootWindow(d);
        var pid = XInternAtom(d, "_NET_WM_PID", false);
        using var other = Process.Start(new ProcessStartInfo("sleep", "60") { UseShellExecute = false })!;
        var windows = new System.Collections.Generic.List<IntPtr>();
        IntPtr Make(int x, int y, ulong rgb, long ownerPid, bool overrideRedirect, string? wmClass)
        {
            var w = XCreateSimpleWindow(d, root, x, y, 120, 120, 0, 0, rgb);
            if (overrideRedirect)
            {
                var attrs = Marshal.AllocHGlobal(112);
                for (int i = 0; i < 112; i += 8) Marshal.WriteInt64(attrs, i, 0);
                Marshal.WriteInt32(attrs, 88, 1);   // XSetWindowAttributes.override_redirect
                XChangeWindowAttributes(d, w, 1 << 9 /* CWOverrideRedirect */, attrs);
                Marshal.FreeHGlobal(attrs);
            }
            XChangeProperty(d, w, pid, (IntPtr)6 /* CARDINAL */, 32, 0, new[] { ownerPid }, 1);
            if (wmClass != null)
            {
                var cls = System.Text.Encoding.ASCII.GetBytes($"{wmClass}\0{wmClass}\0");
                XChangeProperty(d, w, (IntPtr)67 /* WM_CLASS */, (IntPtr)31 /* STRING */, 8, 0, cls, cls.Length);
            }
            XMapRaised(d, w);
            windows.Add(w);
            return w;
        }
        var saved = X11DesktopCapture.ExtraLeaveOut;
        try
        {
            long me = Environment.ProcessId;
            Make(20, 20, 0x0000FF, other.Id, overrideRedirect: true, wmClass: "ccp-overlay");   // another app: blue, stays
            Make(160, 20, 0xFF0000, me, overrideRedirect: false, wmClass: "CCP.Avalonia");      // our panel: red, stays
            Make(300, 20, 0xFF00FF, me, overrideRedirect: true, wmClass: null);                 // our overlay: magenta, out
            Make(20, 160, 0x00FF00, me, overrideRedirect: false, wmClass: "ccp-overlay");       // our tagged overlay: green, out
            var host = Make(160, 160, 0xFFFF00, me, overrideRedirect: false, wmClass: null);    // an adopted drain host: yellow, out
            X11DesktopCapture.ExtraLeaveOut = w => w == host;
            XSync(d, false);
            Thread.Sleep(300);

            using var capture = new X11DesktopCapture();
            var (w, h) = DesktopFrameRules.SmallSize(sw, sh, 4);
            var px = new byte[w * h * 4];
            Assert.True(capture.Capture(0, 0, sw, sh, 4, px, out int gotW, out int gotH), capture.LastFailure);
            Assert.Equal((w, h), (gotW, gotH));
            (byte B, byte G, byte R) At(int x, int y) { int i = ((y / 4) * w + x / 4) * 4; return (px[i], px[i + 1], px[i + 2]); }
            Assert.Equal((255, 0, 0), At(80, 80));                       // blue (BGR) from another app
            Assert.Equal((0, 0, 255), At(220, 80));                      // our panel
            Assert.NotEqual((255, 0, 255), At(360, 80));                 // our override-redirect overlay is not in it
            Assert.NotEqual((0, 255, 0), At(80, 220));                   // nor our tagged overlay
            Assert.NotEqual((0, 255, 255), At(220, 220));                // nor the adopted host
            Assert.Equal(3, capture.LastLeftOut);
            Assert.True(px[3] == 255 && px[^1] == 255);                  // opaque, as the GDI frame
        }
        finally
        {
            X11DesktopCapture.ExtraLeaveOut = saved;
            foreach (var w in windows) XDestroyWindow(d, w);
            XSync(d, false);
            XCloseDisplay(d);
            try { other.Kill(); } catch { }
        }
    }
}
