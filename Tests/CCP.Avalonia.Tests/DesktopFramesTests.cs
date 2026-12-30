using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using Tmds.DBus.Protocol;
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
            var pump = BrainDrainOverlay.CreatePump(monitor, TimeSpan.FromMilliseconds(10), new BrainDrainOverlay.PumpLook(4, false));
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
            Assert.Null(BrainDrainOverlay.CreatePump(new PixelRect(0, 0, 800, 600), TimeSpan.FromMilliseconds(30), new BrainDrainOverlay.PumpLook(4, false)));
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

    /// <summary>The drain's frame is premultiplied and thins at the monitor edges (WPF's Decal blur): an edge pixel
    /// of coverage k showed s = a * o + (1 - a * k) * d, so the desktop comes back exactly there too.</summary>
    [Fact]
    public void Unblend_reads_a_thin_edge_pixel_by_its_coverage()
    {
        byte[] desktop = { 10, 200, 90, 255 }, overlay = { 120, 10, 64, 128 };   // premultiplied, half coverage
        var screen = new byte[4];
        for (int c = 0; c < 3; c++) screen[c] = (byte)Math.Round(0.6 * overlay[c] + (1 - 0.6 * 128 / 255.0) * desktop[c]);
        Assert.True(DesktopFrameRules.Unblend(screen, overlay, 0.6, 4));
        for (int c = 0; c < 3; c++) Assert.InRange(screen[c], desktop[c] - 2, desktop[c] + 2);
    }

    // ---- the Wayland ScreenCast source ----

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(false, "replacement")]
    [InlineData(true, "replacement")]
    public void Fresh_selection_supersedes_the_stale_grant_even_if_storage_fails(bool denyWrite, string? next)
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "previous");
            bool deny = false;
            var grant = new PortalFrameSource.RestoreGrant(() => deny ? throw new IOException("test") : path);
            Assert.Equal("previous", grant.Read(false));
            Assert.Null(grant.Read(true));
            Assert.Throws<OperationCanceledException>(() => grant.Accept("late", new CancellationToken(true)));
            Assert.Equal("previous", File.ReadAllText(path));
            deny = denyWrite;
            grant.Accept(next, CancellationToken.None);
            deny = false;
            Assert.Equal(next, grant.Read(false));
            Assert.Equal(denyWrite ? "previous" : next, File.Exists(path) ? File.ReadAllText(path) : null);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void A_partial_grant_never_fills_an_unshared_or_stale_target()
    {
        var left = (0, 0, 1920, 1080);
        var right = (1920, 0, 1920, 1080);
        var all = new[] { left, right };
        Assert.Equal(-1, DesktopFrameRules.MatchStream(new[] { right }, left, all));
        Assert.Equal(0, DesktopFrameRules.MatchStream(new[] { right }, right, all));
        Assert.Equal(-1, DesktopFrameRules.MatchStream(new[] { right }, right, new[] { left }));
        Assert.Equal(-1, DesktopFrameRules.MatchStream(new[] { right }, left, new[] { left }));
        Assert.Equal(-1, DesktopFrameRules.MatchStream(all, left, new[] { left }));
        Assert.Equal(-1, DesktopFrameRules.MatchStream(new[] { left, left }, right, all));

        var third = (3840, 0, 1920, 1080);
        // The first two 1920-wide displays at 2x put the third at logical x=1920.
        Assert.Equal(-1, DesktopFrameRules.MatchStream(new[] { right }, right, new[] { left, right, third }));
        Assert.Equal(-1, DesktopFrameRules.MatchStream(new[] { right }, third, new[] { left, right, third }));
        var ambiguous = new[] { (1400, 0, 1920, 1080) };
        Assert.Equal(-1, DesktopFrameRules.MatchStream(ambiguous, right, new[] { left, right, third }));
        Assert.Equal(-1, DesktopFrameRules.MatchStream(ambiguous, third, new[] { left, right, third }));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Full_rows_and_columns_follow_display_order_across_scale_changes(int alignment)
    {
        int offset = 180 * alignment;
        var physical = new[] { (0, offset, 1920, 1080), (1920, offset, 1920, 1080), (3840, 0, 2560, 1440), (6400, 0, 2560, 1440) };
        var logical = new[] { (5120, offset, 1280, 720), (3840, offset, 1280, 720), (1920, 0, 1920, 1080), (0, 0, 1920, 1080) };
        for (int axis = 0; axis < 2; axis++)
        {
            for (int i = 0; i < physical.Length; i++)
                Assert.Equal(3 - i, DesktopFrameRules.MatchStream(logical, physical[i], physical));
            physical = physical.Select(m => (m.Item2, m.Item1, m.Item4, m.Item3)).ToArray();
            logical = logical.Select(m => (m.Item2, m.Item1, m.Item4, m.Item3)).ToArray();
        }
    }

    [Fact]
    public void A_portal_stream_without_a_position_does_not_claim_the_origin_monitor()
    {
        var results = new Dictionary<string, VariantValue>
        {
            ["streams"] = new Array<Struct<uint, Dict<string, VariantValue>>>(new[]
            {
                Struct.Create(7u, new Dict<string, VariantValue>
                {
                    ["size"] = VariantValue.Variant(VariantValue.Struct(1920, 1080)),
                }),
            }).AsVariantValue(),
        };
        var stream = Assert.Single(PortalFrameSource.Streams(results));
        Assert.Equal(1920, stream.Rect.W);
        var left = (0, 0, 1920, 1080);
        Assert.Equal(-1, DesktopFrameRules.MatchStream(new[] { stream.Rect }, left, new[] { left, (1920, 0, 1920, 1080) }));
        Assert.Equal(0, DesktopFrameRules.MatchStream(new[] { stream.Rect }, left, new[] { left }));
    }

    [Fact]
    public void Unblend_leaves_the_undertow_lens_alone()
    {
        // 4x1 frame, lens centred on pixel 0, radius 0.9: pixel 0 is already the desktop, the rest is blended.
        var overlay = new byte[16];
        var screen = new byte[16];
        for (int p = 0; p < 4; p++) { overlay[p * 4] = 240; overlay[p * 4 + 3] = 255; screen[p * 4] = (byte)(p == 0 ? 50 : Math.Round(.5 * 240 + .5 * 50)); screen[p * 4 + 3] = 255; }
        Assert.True(DesktopFrameRules.Unblend(screen, overlay, .5, 4, 1, (0.5, 0.5, 0.9)));
        for (int p = 0; p < 4; p++) Assert.InRange(screen[p * 4], 48, 52);
    }

    [Theory]
    [InlineData(0, 0)]     // left monitor
    [InlineData(2560, 1)]  // right monitor
    public void Each_monitor_reads_the_stream_at_its_own_place(int monitorX, int expected)
    {
        // The portal reports logical pixels (a 2x scaled 2560 wide left screen is 1280 wide), Avalonia device pixels.
        var streams = new[] { (0, 0, 1280, 720), (1280, 0, 1920, 1080) };
        var monitors = new[] { (0, 0, 2560, 1440), (2560, 0, 1920, 1080) };
        var monitor = monitors.First(m => m.Item1 == monitorX);
        Assert.Equal(expected, DesktopFrameRules.MatchStream(streams, monitor, monitors));
        Assert.Equal(0, DesktopFrameRules.MatchStream(new[] { (0, 0, 1280, 720) }, monitors[0], new[] { monitors[0] }));
        Assert.Equal(-1, DesktopFrameRules.MatchStream(new[] { (0, 0, 10, 10) }, monitor, monitors));
        Assert.Equal(-1, DesktopFrameRules.MatchStream(Array.Empty<(int, int, int, int)>(), monitor, monitors));
    }

    [Fact]
    public void The_stream_asks_for_raw_shared_memory_video_and_reads_the_negotiated_format()
    {
        var enumFormat = SpaPods.EnumFormat();
        Assert.Equal(0, enumFormat.Length % 8);
        Assert.Equal(enumFormat.Length - 8, BitConverter.ToInt32(enumFormat, 0));
        Assert.Equal(15, BitConverter.ToInt32(enumFormat, 4));                      // SPA_TYPE_Object
        Assert.Equal((1920, 1080, false), SpaPods.ReadVideoFormat(enumFormat));     // the choice defaults: BGRx at 1920x1080
        var buffers = SpaPods.ShmBuffers();
        Assert.Equal(0x40004, BitConverter.ToInt32(buffers, 8));                    // SPA_TYPE_OBJECT_ParamBuffers
        Assert.Equal((1 << 1) | (1 << 2), BitConverter.ToInt32(buffers, buffers.Length - 8)); // MemPtr | MemFd only
        Assert.Null(SpaPods.ReadVideoFormat(new byte[] { 8, 0, 0, 0, 4, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0 }));
    }

    private sealed class PendingSource : IDesktopFrameSource
    {
        public bool IsPending = true, IsUsable = true;
        public string Name => "pending";
        public bool Usable => IsUsable;
        public bool Pending => IsPending;
        public BrainDrainCapturePump.Frame? Capture(PixelRect monitor, int downscale) => null;
    }

    [Fact]
    public void Explicit_melt_retries_an_absent_portal_but_never_a_cancelled_share()
    {
        var source = new PendingSource();
        WithLinux(source, seeThrough: true, _ =>
        {
            DesktopFrames.GetEnv = n => n == "XDG_SESSION_TYPE" ? "wayland" : null;
            int probes = 0;
            DesktopFrames.Factory = _ => ++probes == 1 ? null : source;
            Assert.False(DesktopFrames.Available);
            Assert.False(DesktopFrames.Available);
            Assert.Equal(1, probes);
            DesktopFrames.RetryMissingPortal();
            Assert.True(DesktopFrames.Available);
            source.IsUsable = false;
            DesktopFrames.RetryMissingPortal();
            Assert.False(DesktopFrames.Available);
            Assert.Equal(2, probes);
        });
    }

    [Fact]
    public void Portal_retry_capture_resets_refused_state_while_passive_available_stays_false()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-portal-retry-");
        var savedTokenPath = PortalFrameSource.TokenPath;
        using var portal = new PortalFrameSource();
        try
        {
            PortalFrameSource.TokenPath = () => Path.Combine(dir.FullName, "screencast-restore-token");
            WithLinux(portal, seeThrough: true, _ =>
            {
                DesktopFrames.GetEnv = n => n == "XDG_SESSION_TYPE" ? "wayland" : null;
                Assert.True(DesktopFrames.Available);

                portal.Fail(1, "Start");
                Assert.False(portal.Usable);
                Assert.False(portal.Pending);
                Assert.False(DesktopFrames.Available);

                DesktopFrames.RetryMissingPortal();
                Assert.False(DesktopFrames.Available);

                portal.RetryCapture(chooseScreens: false);
                Assert.True(portal.Usable);
                Assert.True(DesktopFrames.Available);
            });
        }
        finally
        {
            PortalFrameSource.TokenPath = savedTokenPath;
            try { dir.Delete(recursive: true); } catch { }
        }
    }

    [Fact]
    public void Restore_token_is_cleared_on_non_cancel_failure_and_preserved_on_cancel()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-portal-token-");
        var tokenFile = Path.Combine(dir.FullName, "screencast-restore-token");
        var savedTokenPath = PortalFrameSource.TokenPath;
        using var portal = new PortalFrameSource();
        try
        {
            File.WriteAllText(tokenFile, "grant-direct");
            var grant = new PortalFrameSource.RestoreGrant(() => tokenFile);
            Assert.Equal("grant-direct", grant.Read(false));
            grant.Clear();
            Assert.Null(grant.Read(false));
            Assert.False(File.Exists(tokenFile));

            PortalFrameSource.TokenPath = () => tokenFile;
            File.WriteAllText(tokenFile, "grant-valid");
            portal.Fail(1, "Start");
            Assert.False(portal.Usable);
            Assert.True(File.Exists(tokenFile));
            Assert.Equal("grant-valid", File.ReadAllText(tokenFile));

            portal.RetryCapture(false);
            Assert.True(portal.Usable);
            portal.Fail(2, "Start");
            Assert.True(portal.Usable);
            Assert.False(File.Exists(tokenFile));
        }
        finally
        {
            PortalFrameSource.TokenPath = savedTokenPath;
            try { dir.Delete(recursive: true); } catch { }
        }
    }

    private static byte[] MakeFormatPod(uint? format, (int W, int H)? size)
    {
        var b = new List<byte>();
        void U32(uint v) => b.AddRange(BitConverter.GetBytes(v));
        void Pad() { while (b.Count % 8 != 0) b.Add(0); }
        U32(0); U32(15);      // placeholder body size, SPA_TYPE_Object
        U32(0x40003); U32(4); // SPA_TYPE_OBJECT_Format, SPA_PARAM_Format
        if (format is { } fmt)
        {
            U32(0x20001); U32(0); U32(4); U32(3); // KeyVideoFormat, SPA_TYPE_Id
            U32(fmt); Pad();
        }
        if (size is { } sz)
        {
            U32(0x20003); U32(0); U32(8); U32(10); // KeyVideoSize, SPA_TYPE_Rectangle
            U32((uint)sz.W); U32((uint)sz.H); Pad();
        }
        var bytes = b.ToArray();
        BitConverter.GetBytes(bytes.Length - 8).CopyTo(bytes, 0);
        return bytes;
    }

    [Fact]
    public void Unsupported_10bit_format_and_unmapped_dmabuf_fail_fast_while_idle_stream_waits()
    {
        var emptyPod = MakeFormatPod(format: null, size: null);
        var tenBitPod = MakeFormatPod(format: 37u /* xRGB2101010 */, size: (1920, 1080));
        Assert.False(SpaPods.ReadVideoFormatRaw(emptyPod, out _, out _, out _));
        Assert.Null(SpaPods.ReadVideoFormat(emptyPod));
        Assert.True(SpaPods.ReadVideoFormatRaw(tenBitPod, out int w, out int h, out uint fmt));
        Assert.Equal((1920, 1080, 37u), (w, h, fmt));
        Assert.Null(SpaPods.ReadVideoFormat(tenBitPod));

        var tenBitStream = PipeWireStream.CreateForTest();
        int shmCalls = 0;
        tenBitStream.HandleFormatPod(emptyPod, () => shmCalls++);
        Assert.False(tenBitStream.Failed);
        Assert.False(tenBitStream.FormatReady);
        Assert.Equal(0, shmCalls);
        tenBitStream.HandleFormatPod(tenBitPod, () => shmCalls++);
        Assert.True(tenBitStream.Failed);
        Assert.False(tenBitStream.FormatReady);
        Assert.Equal(0, shmCalls);

        var dmabufStream = PipeWireStream.CreateForTest();
        dmabufStream.HandleFormatPod(SpaPods.EnumFormat(), () => shmCalls++);
        Assert.True(dmabufStream.FormatReady);
        Assert.False(dmabufStream.Failed);
        Assert.Equal(1, shmCalls);

        dmabufStream.HandleUnmappedBuffer(() => shmCalls++);
        Assert.Equal(2, shmCalls); // Re-requested SHM buffers once on first unmapped frame.
        Assert.False(dmabufStream.Failed);
        dmabufStream.HandleUnmappedBuffer(() => shmCalls++);
        Assert.Equal(2, shmCalls); // Never spams update_params.
        Assert.False(dmabufStream.Failed);
        dmabufStream.HandleUnmappedBuffer(() => shmCalls++);
        Assert.True(dmabufStream.Failed);

        var monitor = new PixelRect(0, 0, 1920, 1080);
        using var portal = new PortalFrameSource();

        // Idle desktop: negotiated format with 0 frames past the 6 s window stays Waiting without false failure.
        var idleStream = PipeWireStream.CreateForTest();
        idleStream.HandleFormatPod(SpaPods.EnumFormat(), () => { });
        portal.SetSessionForTest(Environment.TickCount64 - 10_000, (monitor, idleStream));
        Assert.True(portal.Pending);
        Assert.Equal(FrameStart.Waiting, portal.Startup(monitor));

        // Once the first frame arrives, Pending clears and Startup reports Granted.
        idleStream.RecordFrameForTest();
        Assert.False(portal.Pending);
        Assert.Equal(FrameStart.Granted, portal.Startup(monitor));

        // An unnegotiated stream past 6 s or a failed 10-bit/DMABUF stream fails promptly.
        var unnegotiated = PipeWireStream.CreateForTest();
        portal.SetSessionForTest(Environment.TickCount64 - 10_000, (monitor, unnegotiated));
        Assert.False(portal.Pending);
        Assert.Equal(FrameStart.Failed, portal.Startup(monitor));

        portal.SetSessionForTest(Environment.TickCount64, (monitor, dmabufStream));
        Assert.False(portal.Pending);
        Assert.Equal(FrameStart.Failed, portal.Startup(monitor));
    }

    [Fact]
    public void An_open_share_dialog_is_pending_and_a_cancelled_one_falls_back()
    {
        var source = new PendingSource();
        WithLinux(source, seeThrough: true, _ =>
        {
            Assert.True(BrainDrainOverlay.FramesAvailable());
            Assert.True(DesktopFrames.Pending());           // the first-frame watchdog waits, no toast
            source.IsPending = false; source.IsUsable = false;
            Assert.False(DesktopFrames.Pending());
            Assert.False(DesktopFrames.Available);          // cancelled: the drain falls back (KWin's blur or the toast)
            Assert.Null(BrainDrainOverlay.CreatePump(new PixelRect(0, 0, 800, 600),
                TimeSpan.FromMilliseconds(30), new BrainDrainOverlay.PumpLook(4, false)));
            Assert.False(BrainDrainOverlay.FramesAvailable());
            Assert.False(UndertowOverlay.HostedHere);
        });
    }

    [Fact]
    public System.Threading.Tasks.Task A_wayland_session_carries_the_blur_alpha_in_its_pixels() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var (getEnv, onWindows, invalidate) = (DesktopFrames.GetEnv, DesktopFrames.OnWindows, BrainDrainOverlay.InvalidateFrame);
        try
        {
            int invalidated = 0;
            BrainDrainOverlay.InvalidateFrame = _ => invalidated++;
            DesktopFrames.OnWindows = () => false;
            DesktopFrames.GetEnv = n => n switch { "WAYLAND_DISPLAY" => "wayland-0", "XDG_SESSION_TYPE" => "wayland", "DISPLAY" => ":1", _ => null };
            Assert.True(DesktopFrames.PixelAlpha());   // sway ignores an XWayland window's opacity; pixels blend everywhere
            var canvas = new UndertowCanvas();
            Assert.True(BrainDrainOverlay.PixelAlpha(canvas, 0.5));
            Assert.Equal(128, canvas.Alpha);
            Assert.Equal(1, invalidated);
            DesktopFrames.GetEnv = n => n switch { "XDG_SESSION_TYPE" => "x11", "DISPLAY" => ":1", _ => null };
            Assert.False(DesktopFrames.PixelAlpha());  // X11 keeps the window opacity, as Windows does
            Assert.False(BrainDrainOverlay.PixelAlpha(canvas, 0.3));
            Assert.Equal(128, canvas.Alpha);
        }
        finally { (DesktopFrames.GetEnv, DesktopFrames.OnWindows, BrainDrainOverlay.InvalidateFrame) = (getEnv, onWindows, invalidate); }
        return System.Threading.Tasks.Task.CompletedTask;
    });

    [Fact]
    public void The_pipewire_stream_reads_a_live_video_node()
    {
        // Opt-in: a private PipeWire with a known BGRx test source, e.g.
        //   gst-launch-1.0 videotestsrc pattern=solid-color foreground-color=0xff2080c0 ! video/x-raw,format=BGRx,width=640,height=360 ! pipewiresink mode=provide
        // and CCP_TEST_PIPEWIRE_NODE set to its node id (never the developer's own screen share).
        if (!uint.TryParse(Environment.GetEnvironmentVariable("CCP_TEST_PIPEWIRE_NODE"), out var node))
            Assert.Skip("Set CCP_TEST_PIPEWIRE_NODE to a private PipeWire video test source");
        using var pw = new PipeWireStream.Connection(-1);
        var stream = pw.Open(node);
        var small = new byte[160 * 90 * 4];
        Assert.True(SpinWait.SpinUntil(() => stream.TakeSmall(small, 160, 90), TimeSpan.FromSeconds(10)), "no frame within 10 s");
        Assert.Equal((640, 360), stream.Size);
        // 0xff2080c0 is ARGB: R 0x20, G 0x80, B 0xC0; the small frame is BGRA.
        Assert.InRange(small[0], 0xC0 - 4, 0xC0 + 4);
        Assert.InRange(small[1], 0x80 - 4, 0x80 + 4);
        Assert.InRange(small[2], 0x20 - 4, 0x20 + 4);
        Assert.Equal(255, small[3]);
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
