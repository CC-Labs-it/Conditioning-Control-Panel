using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.WallpaperEngine;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Lane h5 (2026-12-09): Studio > Wallpaper > Dynamic on this head, ported from WPF 7.4.5 DynamicWallpaperService. The
/// build (Core DynamicCollageBuilder) runs on real animated gifs written here, the Skia draw the Linux window uses is
/// proven by two frames that differ where the tiles move, and the lifecycle (first collage before any window, stop
/// never waits, a device that fails hands over to Static) runs against a fake backend. Nothing here opens a window
/// on the desktop of the machine running the tests.
/// </summary>
public sealed class DynamicWallpaperTests
{
    [Fact]
    public void ShortLoopStaysInPhaseAfterCoveredTicks()
    {
        int[] delays = [20, 20];
        int frame = 0;
        double clock = 0;
        for (int i = 0; i < 100; i++)
            DynamicFrameBudget.Advance(delays, ref frame, ref clock, 100, 1);
        Assert.Equal(0, frame);
        Assert.Equal(0, clock);
        Assert.True(DynamicFrameBudget.Advance(delays, ref frame, ref clock, 33, 1));
        Assert.Equal(1, frame);
        Assert.Equal(13, clock);
    }

    private const string ProofDir = "C:/Projects/ccp-p9-proof/h5";

    // ================================================================ a tiny GIF writer (Skia decodes gifs, it does not write them)

    /// <summary>An animated GIF89a: a 256-colour ramp palette, uncompressed LZW (a clear code every 250 pixels keeps
    /// every code 9 bits), one full frame per entry with its delay.</summary>
    internal static void WriteGif(string path, int w, int h, IReadOnlyList<byte[]> frames, int delayCs)
    {
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);
        bw.Write("GIF89a"u8.ToArray());
        bw.Write((ushort)w); bw.Write((ushort)h);
        bw.Write((byte)0xF7); bw.Write((byte)0); bw.Write((byte)0);   // global table, 256 entries
        for (int i = 0; i < 256; i++)
        {
            var c = SKColor.FromHsv(i * 360f / 256f, 70, 50 + (i % 4) * 15);
            bw.Write(c.Red); bw.Write(c.Green); bw.Write(c.Blue);
        }
        bw.Write(new byte[] { 0x21, 0xFF, 0x0B }); bw.Write("NETSCAPE2.0"u8.ToArray()); bw.Write(new byte[] { 3, 1, 0, 0, 0 });
        foreach (var frame in frames)
        {
            bw.Write(new byte[] { 0x21, 0xF9, 4, 0x04 }); bw.Write((ushort)delayCs); bw.Write((byte)0); bw.Write((byte)0);
            bw.Write((byte)0x2C); bw.Write((ushort)0); bw.Write((ushort)0); bw.Write((ushort)w); bw.Write((ushort)h); bw.Write((byte)0);
            bw.Write((byte)8);
            var bits = new List<byte>();
            int acc = 0, n = 0;
            void Emit(int code) { acc |= code << n; n += 9; while (n >= 8) { bits.Add((byte)(acc & 0xFF)); acc >>= 8; n -= 8; } }
            for (int i = 0; i < frame.Length; i++) { if (i % 250 == 0) Emit(256); Emit(frame[i]); }
            Emit(257);
            if (n > 0) bits.Add((byte)(acc & 0xFF));
            for (int i = 0; i < bits.Count; i += 255)
            {
                int len = Math.Min(255, bits.Count - i);
                bw.Write((byte)len);
                bw.Write(bits.GetRange(i, len).ToArray());
            }
            bw.Write((byte)0);
        }
        bw.Write((byte)0x3B);
    }

    /// <summary>A moving ring: every frame a different phase, so a moving tile is plainly a different picture.</summary>
    internal static string PaintGif(string dir, int index, int w = 160, int h = 120, int frameCount = 6)
    {
        var frames = new List<byte[]>();
        for (int f = 0; f < frameCount; f++)
        {
            var px = new byte[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    double dx = x - w / 2.0, dy = y - h / 2.0;
                    double r = Math.Sqrt(dx * dx + dy * dy);
                    px[y * w + x] = (byte)((int)(r * 3 + f * 40 + index * 37) & 0xFF);
                }
            frames.Add(px);
        }
        var path = Path.Combine(dir, $"moving-{index:00}.gif");
        WriteGif(path, w, h, frames, 8);
        return path;
    }

    private static DynamicBuildInput Input(string imagesRoot, string assetsRoot, CollageLayout layout, params (int X, int Y, int W, int H)[] monitors)
    {
        var input = new DynamicBuildInput { Layout = layout, AccentHex = "#E84393", BackgroundHex = "#08080C", Monitors = monitors.ToList() };
        input.SetSourcesForTests(assetsRoot, imagesRoot);
        return input;
    }

    [Fact]
    public void The_build_decodes_the_gifs_rolls_moving_tiles_and_a_frame_advance_shows_them_move()
    {
        var root = Directory.CreateTempSubdirectory("ccp-dyn-build-").FullName;
        try
        {
            var images = Path.Combine(root, "images");
            WallpaperProofTests.PaintPictures(images, 10);
            for (int i = 0; i < 8; i++) PaintGif(images, i);
            using (var probe = SKCodec.Create(Path.Combine(images, "moving-00.gif")))
            {
                Assert.NotNull(probe);
                Assert.Equal(6, probe.FrameCount);
            }

            var builder = new DynamicCollageBuilder<SKImage>((surface, _, _) => surface.Snapshot());
            using var set = builder.Build(Input(images, root, CollageLayout.SideHero, (0, 0, 1280, 720), (1280, 0, 800, 1280)), CancellationToken.None);
            Assert.NotNull(set);
            Assert.Equal(2, set!.Screens.Count);
            Assert.Equal(800f, set.Screens[1].RefW);   // each monitor planned at its own size (#1544)
            Assert.True(set.MovingGif > 0, "some gif tiles move");
            Assert.True(set.MovingGif <= 2 * DynamicCollageBuilder<SKImage>.AnimatedCap);
            var moving = set.Screens.SelectMany(s => s.Tiles).Where(t => t.Frames.Count > 1).ToList();
            Assert.NotEmpty(moving);
            Assert.All(moving, t => Assert.Equal(6, t.Frames.Count));
            Assert.All(moving, t => Assert.All(t.Delays, d => Assert.Equal(80, d)));
            Assert.NotNull(set.Screens[0].Base);
            Assert.NotNull(set.Screens[0].Overlay);
            Assert.Same(set.Screens[1], set.For(1280, 0, 800, 1280));

            using var a = SKSurface.Create(new SKImageInfo(1280, 720, SKColorType.Bgra8888, SKAlphaType.Premul));
            using var b = SKSurface.Create(new SKImageInfo(1280, 720, SKColorType.Bgra8888, SKAlphaType.Premul));
            DynamicSkiaDraw.Draw(a.Canvas, set.Screens[0], 1280, 720, 1f, 1f);
            Assert.False(set.Advance(40, 1.0), "half a frame: nothing changes yet");
            Assert.True(set.Advance(40, 1.0), "a whole frame later the moving tiles show their next frame");
            DynamicSkiaDraw.Draw(b.Canvas, set.Screens[0], 1280, 720, 1f, 1f);
            using var ia = a.Snapshot();
            using var ib = b.Snapshot();
            using var pa = ia.PeekPixels();
            using var pb = ib.PeekPixels();
            int differ = 0;
            for (int y = 0; y < 720; y += 4)
                for (int x = 0; x < 1280; x += 4)
                    if (pa.GetPixelColor(x, y) != pb.GetPixelColor(x, y)) differ++;
            bool anyMovingOnFirst = set.Screens[0].Tiles.Any(t => t.Frames.Count > 1);
            if (anyMovingOnFirst) Assert.True(differ > 50, $"only {differ} sampled pixels moved");

            if (Directory.Exists("C:/Projects"))
            {
                Directory.CreateDirectory(ProofDir);
                using (var data = ia.Encode(SKEncodedImageFormat.Png, 90)) File.WriteAllBytes(Path.Combine(ProofDir, "dynamic-frame-1.png"), data.ToArray());
                using (var data = ib.Encode(SKEncodedImageFormat.Png, 90)) File.WriteAllBytes(Path.Combine(ProofDir, "dynamic-frame-2.png"), data.ToArray());
            }

            // Gentle Visuals runs the gifs slower: at a third of the speed a whole frame is no longer enough.
            Assert.False(set.Advance(80, 1.0 / 3.0));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void The_build_refuses_a_library_with_fewer_than_two_pictures()
    {
        var root = Directory.CreateTempSubdirectory("ccp-dyn-few-").FullName;
        try
        {
            var images = Path.Combine(root, "images");
            WallpaperProofTests.PaintPictures(images, 1);
            var builder = new DynamicCollageBuilder<SKImage>((surface, _, _) => surface.Snapshot());
            Assert.Null(builder.Build(Input(images, root, CollageLayout.FillerOnly, (0, 0, 640, 480)), CancellationToken.None));
        }
        finally { Directory.Delete(root, true); }
    }

    // ================================================================ lifecycle against a fake backend

    private sealed class FakeBackend : DynamicWallpaperBase<SKImage>
    {
        public bool DeviceOk = true;
        public int Draws, SurfacesMade;
        public readonly ManualResetEventSlim Drew = new(false);
        private volatile bool _exit;
        private bool _surfaces;

        public FakeBackend(WallpaperHost host) : base(host) { }
        protected override string Backend => "test";
        protected override bool InitDevice() => DeviceOk;
        protected override bool PrepareDesktop() => true;
        protected override void RunLoop()
        {
            _exit = false;
            while (!_exit && Active) { RenderTick(); Thread.Sleep(5); }
        }
        protected override void RequestThreadExit() => _exit = true;
        protected override bool CreateSurfaces() { SurfacesMade++; _surfaces = true; return true; }
        protected override bool HasSurfaces => _surfaces;
        protected override void MarkAllDirty() { }
        protected override void UpdateDesktopState() { }
        protected override bool DrawSurfaces(DynamicCollageSet<SKImage> current, DynamicCollageSet<SKImage>? outgoing, float fade, bool dirty)
        {
            if (dirty) { Draws++; Drew.Set(); }
            return true;
        }
        protected override void DestroySurfaces() => _surfaces = false;
        protected override void ReleaseDevice() { }
        protected override SKImage UploadFrame(SKSurface surface, int w, int h) => surface.Snapshot();
    }

    private sealed class NoDesk : IWallpaperPlatform
    {
        public int Applies;
        public string? Capture() => "own";
        public bool Apply(string path) { Applies++; return true; }
        public bool Restore(string snapshot) => true;
    }

    [Fact]
    public Task Dynamic_starts_with_the_engine_builds_before_any_window_and_stops_without_waiting() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var root = Directory.CreateTempSubdirectory("ccp-dyn-life-").FullName;
        var settings = new AppSettings { CollageWallpaperEnabled = true, CollageMode = WallpaperMode.Dynamic, CollageWallpaperRotate = false };
        var desk = new NoDesk();
        var host = new WallpaperHost(desk) { Settings = () => settings, EngineRunning = () => true };
        var fake = new FakeBackend(host);
        try
        {
            var images = Path.Combine(root, "images");
            WallpaperProofTests.PaintPictures(images, 6);
            PaintGif(images, 1);
            fake.InputOverride = () => Input(images, root, CollageLayout.CenterHero, (0, 0, 800, 600));
            host.Dynamic = fake;
            Assert.True(host.ShouldRunDynamic(settings));

            host.StartCollage();
            Assert.True(fake.IsRunning);
            Assert.False(host.CollageRunning, "Dynamic never writes a wallpaper");
            for (int i = 0; i < 400 && !fake.Drew.IsSet; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(25); }
            Assert.True(fake.Drew.IsSet, "the first collage arrived and was drawn");
            Assert.Equal(1, fake.SurfacesMade);
            Assert.Equal(0, desk.Applies);

            var sw = System.Diagnostics.Stopwatch.StartNew();
            host.StopCollage();   // panic runs through here: it must not wait on the render thread
            Assert.True(sw.ElapsedMilliseconds < 250, $"Stop took {sw.ElapsedMilliseconds} ms");
            Assert.False(fake.IsRunning);
            Assert.True(fake.WaitStopped(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            fake.Stop();
            fake.WaitStopped(TimeSpan.FromSeconds(5));
            Directory.Delete(root, true);
        }
    });

    [Fact]
    public Task A_PC_that_cannot_run_Dynamic_hands_over_to_Static_for_the_run() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var root = Directory.CreateTempSubdirectory("ccp-dyn-fail-").FullName;
        var settings = new AppSettings { CollageWallpaperEnabled = true, CollageMode = WallpaperMode.Dynamic, CollageWallpaperRotate = false };
        var desk = new NoDesk();
        var host = new WallpaperHost(desk) { Settings = () => settings, EngineRunning = () => true, CollageOutputDir = () => root };
        host.Composer = (_, dir, _, _, _) => { var f = Path.Combine(dir, "ccp_collage_x.jpg"); File.WriteAllText(f, "x"); return f; };
        var images = Path.Combine(root, "images");
        WallpaperProofTests.PaintPictures(images, 3);
        host.SelectionSnapshot = () => new CollageSources.Selection { AssetsRoot = root, ImagesRoot = images };
        var fake = new FakeBackend(host) { DeviceOk = false };
        fake.InputOverride = () => Input(images, root, CollageLayout.CenterHero, (0, 0, 800, 600));
        host.Dynamic = fake;
        try
        {
            host.StartCollage();
            for (int i = 0; i < 400 && !host.CollageRunning; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(25); }
            Assert.True(fake.IsUnavailable);
            Assert.True(host.DynamicUnavailable);
            Assert.True(host.CollageRunning, "Static stands in");
            await host.LastCompose;
            await host.WhenIdle;
            Assert.Equal(1, desk.Applies);
        }
        finally
        {
            host.StopCollage();
            await host.WhenIdle;
            fake.WaitStopped(TimeSpan.FromSeconds(5));
            Directory.Delete(root, true);
        }
    });

    // ================================================================ platform rules

    [Theory]
    [InlineData(1, @"C:\a.jpg", true, false, "")]
    [InlineData(0, @"C:\a.jpg", true, false, @"C:\a.jpg")]
    [InlineData(0, @"C:\a.jpg", false, false, null)]
    [InlineData(0, @"C:\cache", true, true, null)]
    [InlineData(2, @"C:\a.jpg", true, false, null)]
    [InlineData(3, @"C:\a.jpg", true, false, null)]
    public void Windows_stop_repaint_resets_a_picture_or_colour_and_only_redraws_a_slideshow(int type, string path, bool exists, bool cache, string? expected)
        => Assert.Equal(expected, WindowsDynamicWallpaper.RepaintTarget(type, path, _ => exists, _ => cache));

    [Fact]
    public void Linux_holds_the_gifs_still_on_battery()
    {
        var root = Directory.CreateTempSubdirectory("ccp-power-").FullName;
        try
        {
            void Supply(string name, string type, string? online)
            {
                var d = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
                File.WriteAllText(Path.Combine(d, "type"), type + "\n");
                if (online != null) File.WriteAllText(Path.Combine(d, "online"), online + "\n");
            }
            Supply("AC", "Mains", "1");
            Supply("BAT0", "Battery", null);
            Assert.False(X11DynamicWallpaper.OnBattery(root));
            File.WriteAllText(Path.Combine(root, "AC", "online"), "0\n");
            Assert.True(X11DynamicWallpaper.OnBattery(root));
            Directory.Delete(Path.Combine(root, "BAT0"), true);
            Assert.False(X11DynamicWallpaper.OnBattery(root), "a desktop without a battery is never 'on battery'");
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Each_platform_gets_its_moving_wallpaper()
    {
        var host = new WallpaperHost(new NoDesk());
        var dynamic = DynamicWallpaperFactory.Create(host);
        if (OperatingSystem.IsWindows()) Assert.IsType<WindowsDynamicWallpaper>(dynamic);
        else if (OperatingSystem.IsLinux()) Assert.IsType<X11DynamicWallpaper>(dynamic);
        Assert.False(dynamic?.IsRunning ?? false);
    }

    [Theory]
    [InlineData(":0", null, "x11", true)]
    [InlineData(":0", null, null, true)]
    [InlineData(":0", "wayland-1", "wayland", false)]
    [InlineData(":0", "wayland-0", null, false)]
    [InlineData(":0", null, "wayland", false)]
    [InlineData(":0", null, "Wayland", false)]
    [InlineData(null, "wayland-0", "wayland", false)]
    [InlineData(null, null, null, false)]
    public void SessionHasX11_rejects_Wayland_and_XWayland_sessions_and_accepts_pure_X11(
        string? display, string? waylandDisplay, string? sessionType, bool expected)
    {
        string? Env(string key) => key switch
        {
            "DISPLAY" => display,
            "WAYLAND_DISPLAY" => waylandDisplay,
            "XDG_SESSION_TYPE" => sessionType,
            _ => null,
        };
        Assert.Equal(expected, X11DynamicWallpaper.SessionHasX11(Env));
    }

    [Fact]
    public void DynamicCollageSet_Advance_marks_only_screens_whose_tiles_changed_as_dirty()
    {
        using var set = new DynamicCollageSet<SKImage>();
        var screen0 = new DynamicCollage<SKImage> { MonX = 0, MonY = 0, MonW = 1920, MonH = 1080 };
        var screen1 = new DynamicCollage<SKImage> { MonX = 1920, MonY = 0, MonW = 2560, MonH = 1440 };
        screen0.Tiles.Add(new DynamicTile<SKImage> { Delays = new[] { 50, 50, 50, 50 } });
        screen1.Tiles.Add(new DynamicTile<SKImage> { Delays = new[] { 200, 200 } });
        set.Screens.Add(screen0);
        set.Screens.Add(screen1);

        Assert.True(set.Advance(60, 1.0));
        Assert.True(screen0.Dirty);
        Assert.False(screen1.Dirty);

        screen0.Dirty = false;
        screen1.Dirty = false;
        Assert.False(set.Advance(20, 1.0));
        Assert.False(screen0.Dirty);
        Assert.False(screen1.Dirty);

        Assert.True(set.Advance(130, 1.0));
        Assert.True(screen0.Dirty);
        Assert.True(screen1.Dirty);
    }

    [Fact]
    public void X11_uses_bounded_cpu_frame_budget_and_30hz_cadence()
    {
        Assert.True(X11DynamicWallpaper.CpuFrameBudgetBytes < DynamicFrameBudget.Bytes);
        Assert.Equal(33, X11DynamicWallpaper.X11TickIntervalMs);

        var root = Directory.CreateTempSubdirectory("ccp-dyn-cap-").FullName;
        try
        {
            var images = Path.Combine(root, "images");
            WallpaperProofTests.PaintPictures(images, 4);
            PaintGif(images, 0);
            PaintGif(images, 1);

            // A tiny 1 KB budget forces moving gifs to freeze to stills instead of blowing RAM.
            var builder = new DynamicCollageBuilder<SKImage>((surface, _, _) => surface.Snapshot(), frameBudgetBytes: 1024);
            using var set = builder.Build(Input(images, root, CollageLayout.FillerOnly, (0, 0, 640, 480)), CancellationToken.None);
            Assert.NotNull(set);
            Assert.Equal(0, set!.MovingGif);
            Assert.True(set.BudgetLeft <= 1024);
        }
        finally { Directory.Delete(root, true); }
    }
}
