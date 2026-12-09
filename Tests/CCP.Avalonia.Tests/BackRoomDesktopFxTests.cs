using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.BackRoom;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services.BackRoom;
using ConditioningControlPanel.Services.BackRoom.Overlays;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The Back Room's desktop effects against WPF 7.4.5 (BackRoomFxServices.cs:125-134, 262-349 and the overlays in
/// Services/BackRoom/Overlays): the flash-burst look, the Brain Drain haze and melt, wash, gif-from, Loom spiral and
/// tunnel, gentle visuals on each, and what a room's StopAll takes back. Set CCP_ROOMFX_PROOF_DIR to save the
/// headless stills of each overlay.
/// </summary>
[Collection("BackRoomOverlays")]
public sealed class BackRoomDesktopFxTests
{
    private static void EnsureApp()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private static string RepoFile(params string[] parts)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var path = Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException(string.Join("/", parts));
    }

    // ---- the flash-burst look (WPF FlashService.cs:1616-1634, 2079, 2392, 2530-2547, 3866) ----------------------

    [Theory]
    [InlineData(1920, 1080, 400, 300)]
    [InlineData(1920, 1080, 300, 900)]
    [InlineData(1080, 1920, 400, 300)]
    public void PeripheralSizeFitsTheSideBox(int sw, int sh, int iw, int ih)
    {
        var screen = new PixelRect(0, 0, sw, sh);
        var (w, h) = FlashOverlay.PeripheralSize(screen, iw, ih);
        bool portrait = sh > sw;
        double maxW = sw * (portrait ? .29 : .18) * 1.2, maxH = sh * (portrait ? .16 : .29) * 1.2;
        double fit = Math.Min(maxW / iw, maxH / ih);
        Assert.Equal((int)(iw * fit), w);
        Assert.Equal((int)(ih * fit), h);
        Assert.True(w <= maxW + 1 && h <= maxH + 1);
    }

    [Fact]
    public void PeripheralPointsSitAtTheSidesNeverTheCentre()
    {
        var screen = new PixelRect(100, 50, 1920, 1080);
        var rng = new Random(7);
        var seen = new HashSet<int>();
        for (int i = 0; i < 50; i++)
        {
            var r = FlashOverlay.PlacePeripheral(screen, 400, 300, rng);
            double cx = r.X + r.Width / 2.0 - screen.X;
            Assert.True(Math.Abs(cx - 1920 * .21) <= 1 || Math.Abs(cx - 1920 * .79) <= 1, $"centre x {cx}");
            Assert.InRange(r.Y, screen.Y, screen.Y + 1080 - r.Height);
            seen.Add(cx < 960 ? 0 : 1);
        }
        Assert.Equal(2, seen.Count);
        var portrait = new PixelRect(0, 0, 1080, 1920);
        var p = FlashOverlay.PlacePeripheral(portrait, 400, 300, new Random(3));
        double cy = p.Y + p.Height / 2.0;
        Assert.True(Math.Abs(cy - 1920 * .23) <= 1 || Math.Abs(cy - 1920 * .77) <= 1, $"centre y {cy}");
    }

    [Fact]
    public void APreviewDriftsInTheThirdOfTheScreenItSitsIn()
    {
        var screen = new PixelRect(0, 0, 1920, 1080);
        Assert.Equal(new PixelRect(0, 0, (int)(1920 * .34), 1080), FlashOverlay.PreviewLane(new PixelRect(300, 400, 200, 150), screen));
        Assert.Equal(new PixelRect(1920 - (int)(1920 * .34), 0, (int)(1920 * .34), 1080), FlashOverlay.PreviewLane(new PixelRect(1400, 400, 200, 150), screen));
        var portrait = new PixelRect(0, 0, 1080, 1920);
        Assert.Equal(new PixelRect(0, 1920 - (int)(1920 * .34), 1080, (int)(1920 * .34)), FlashOverlay.PreviewLane(new PixelRect(400, 1400, 200, 150), portrait));
    }

    [Fact]
    public void APreviewAlwaysDriftsSlowlyInsideItsLane()
    {
        var s = new ConditioningControlPanel.Models.AppSettings { FlashMotionStyle = ConditioningControlPanel.Models.FlashMotionStyle.Still, MotionLevel = ConditioningControlPanel.Models.MotionLevel.Full, FlashDriftSpeed = 1.0 };
        var screen = new PixelRect(0, 0, 1920, 1080);
        var rect = new PixelRect(1500, 300, 200, 150);
        Assert.Null(FlashOverlay.BuildMotion(rect, screen, s, new Random(1)));
        var preview = FlashOverlay.BuildMotion(rect, screen, s, new Random(1), preview: true)!;
        Assert.Equal(ConditioningControlPanel.Models.FlashMotionStyle.DriftBounce, preview.Style);
        Assert.Equal(1920 - (int)(1920 * .34), preview.BoundsX, 3);
        Assert.Equal((int)(1920 * .34), preview.BoundsW, 3);
        var plain = new ConditioningControlPanel.Models.AppSettings { FlashMotionStyle = ConditioningControlPanel.Models.FlashMotionStyle.DriftBounce, MotionLevel = ConditioningControlPanel.Models.MotionLevel.Full, FlashDriftSpeed = 1.0 };
        var full = ConditioningControlPanel.Services.Flash.FlashMotion.Create(ConditioningControlPanel.Models.FlashMotionStyle.DriftBounce,
            rect.X, rect.Y, rect.Width, rect.Height, preview.BoundsX, preview.BoundsY, preview.BoundsW, preview.BoundsH, ConditioningControlPanel.Models.MotionLevel.Full, new Random(1));
        Assert.Equal(Math.Abs(full.Vx) * FlashOverlay.PreviewDriftFactor, Math.Abs(preview.Vx), 6);
        _ = plain;
    }

    // ---- gentle visuals (Services/Safety/GentleVisuals on every overlay) ---------------------------------------

    [Fact]
    public void GentleOffIsExactlyWpfsCurves()
    {
        Assert.Equal(BackRoomOverlayMath.WashRiseMs, BackRoomOverlayGentle.WashRiseMs(false));
        Assert.Equal(BackRoomFxPlan.WashMs, BackRoomOverlayGentle.WashEndMs(BackRoomOverlayGentle.WashRiseMs(false)));
        foreach (var age in new[] { 0.0, 40, 80, 300, 899, 900 })
            Assert.Equal(BackRoomOverlayMath.WashEnvelope(age), BackRoomOverlayGentle.WashEnvelope(age, 80), 9);
        var from = new PxRect(10, 10, 60, 44);
        foreach (var age in new[] { 0.0, 350, 700, 2500, 2999 })
            Assert.Equal(BackRoomOverlayMath.GifFrom(age, 3000, from, 1920, 1080, 4.0 / 3, 1, 1),
                BackRoomOverlayGentle.GifFrom(age, 3000, from, 1920, 1080, 4.0 / 3, 1, 1, false, 900));
        Assert.Equal(500, BackRoomOverlayGentle.SpiralFadeOutMs(false, 2));
        foreach (var age in new[] { 0.0, 600, 1250, 4000, 4300 })
            Assert.Equal(BackRoomOverlayMath.SpiralEnvelope(age, 4000, null), BackRoomOverlayGentle.SpiralEnvelope(age, 4000, null, 500), 9);
        Assert.Equal(80, BackRoomOverlayGentle.FrameDelayMs(40, slow: true, gentleSpeed: 1));
    }

    [Fact]
    public void GentleOnSlowsEveryRiseAndLengthensTheFades()
    {
        int rise = BackRoomOverlayGentle.WashRiseMs(true);
        Assert.Equal(300, rise);
        Assert.Equal(1120, BackRoomOverlayGentle.WashEndMs(rise));
        Assert.Equal(0.5, BackRoomOverlayGentle.WashEnvelope(150, rise), 6);
        Assert.Equal(1, BackRoomOverlayGentle.WashEnvelope(300, rise), 6);
        var f = BackRoomOverlayGentle.GifFrom(150, 3000, new PxRect(0, 0, 60, 44), 1920, 1080, 4.0 / 3, 1, 1, true, 900);
        Assert.Equal(0.5, f.ImageAlpha, 6);
        Assert.Equal(1500, BackRoomOverlayGentle.GifFromFadeMs(true, 1.5));
        Assert.Equal(900, BackRoomOverlayGentle.GifFromFadeMs(true, 0.5));
        Assert.Equal(2000, BackRoomOverlayGentle.SpiralFadeOutMs(true, 2));
        Assert.Equal(0.5, BackRoomOverlayGentle.SpiralEnvelope(5000, 4000, null, 2000), 6);
        Assert.False(BackRoomOverlayGentle.SpiralDone(5900, 4000, null, 2000));
        Assert.True(BackRoomOverlayGentle.SpiralDone(6000, 4000, null, 2000));
        Assert.Equal(160, BackRoomOverlayGentle.FrameDelayMs(40, slow: true, gentleSpeed: 0.5));
    }

    [Theory]
    [InlineData(640, 640, 72, 506)]     // 118 MB of frames at 640: shrunk to fit 72 MB
    [InlineData(1024, 1024, 72, 506)]
    [InlineData(1280, 720, 72, 640)]    // 640 x 360 x 72 fits
    [InlineData(640, 360, 10, 640)]
    [InlineData(4000, 4000, 72, 506)]
    public void LoomDecodesAtTheBudgetedLongSide(int w, int h, int frames, int expected)
    {
        Assert.Equal(expected, RoomLoomSpiralOverlay.FitLongSide((w, h, frames)));
        Assert.Equal(640, RoomLoomSpiralOverlay.FitLongSide(null));
        Assert.Equal(360, RoomLoomSpiralOverlay.FitLongSide((300, 300, 72)));   // never under 360
    }

    // ---- the sink: what a room asks for reaches the desktop -------------------------------------------------

    private sealed class Clock : IFxScheduler
    {
        public long Now = 1000;
        public readonly List<(long At, Action Run, Handle H)> Pending = new();
        public long NowMs => Now;
        public IDisposable After(int delayMs, Action action) { var h = new Handle(); Pending.Add((Now + delayMs, action, h)); return h; }
        public void Advance(long ms)
        {
            var until = Now + ms;
            while (true)
            {
                var next = Pending.Where(p => p.At <= until && !p.H.Cancelled).OrderBy(p => p.At).FirstOrDefault();
                if (next.Run == null) break;
                Pending.Remove(next);
                Now = next.At;
                next.Run();
            }
            Pending.RemoveAll(p => p.H.Cancelled);
            Now = until;
        }
        public sealed class Handle : IDisposable { public bool Cancelled; public void Dispose() => Cancelled = true; }
    }

    private sealed class Seen
    {
        public readonly List<string> Calls = new();
        public readonly List<double> Drain = new();
        public readonly List<string> Kinds = new();
        public (int Amount, int? Ms, int Size, BurstLook Look, CancellationTokenSource Owner)? Burst;
        public CancellationTokenSource? StoppedBurst;
        public (FxRgb Color, double Peak, string? Path, PxRect? Screen)? Wash;
        public (string Path, double Aspect, FxFromTarget Target, int Ms, double Scale, double Dim)? GifFrom;
        public (string Path, int Ms, double Alpha, bool Slow)? Spiral;
        public double? Tunnel;
    }

    private static (RoomDesktopFx Fx, Seen Seen, Clock Clock) Desktop(string? picture = "C:/pics/a.gif", RoomViewport? vp = null)
    {
        var seen = new Seen();
        var clock = new Clock();
        var screens = new[] { new FxScreenInfo(new PxRect(0, 0, 1920, 1080), true), new FxScreenInfo(new PxRect(1920, 0, 2560, 1440), false) };
        var fx = new RoomDesktopFx(new Border(), _ => picture, () => vp, clock)
        {
            Burst = (a, ms, size, look, owner) => seen.Burst = (a, ms, size, look, owner),
            StopBurst = owner => seen.StoppedBurst = owner,
            DrainHold = (o, kind) => { seen.Calls.Add("hold"); seen.Drain.Add(o); seen.Kinds.Add(kind); },
            DrainRamp = o => { seen.Calls.Add("ramp"); seen.Drain.Add(o); },
            DrainRelease = () => seen.Calls.Add("release"),
            WashShow = (c, p, path, px, shown) => { seen.Wash = (c, p, path, px); shown(); },
            StopWash = () => seen.Calls.Add("stop-wash"),
            GifFromShow = (path, aspect, target, ms, scale, dim, shown) => seen.GifFrom = (path, aspect, target, ms, scale, dim),
            StopGifFrom = () => seen.Calls.Add("stop-gif-from"),
            Spiral = (path, ms, alpha, slow) => seen.Spiral = (path, ms, alpha, slow),
            ReleaseSpiral = () => seen.Calls.Add("release-spiral"),
            StopSpiral = () => seen.Calls.Add("stop-spiral"),
            TunnelSet = level => seen.Tunnel = level,
            TunnelCancel = () => seen.Calls.Add("cancel-tunnel"),
            Screens = () => screens,
        };
        return (fx, seen, clock);
    }

    [Fact]
    public void FlashBurstCarriesTheAuthoredLookAndThePlayersDuration()
    {
        var s = ConditioningControlPanel.CoreSettings.Current;
        var old = s.FlashDuration;
        try
        {
            s.FlashDuration = 4;
            var (fx, seen, _) = Desktop();
            fx.FlashBurst(5, 0.8, 334);
            var b = seen.Burst!.Value;
            Assert.Equal(5, b.Amount);
            Assert.Equal(4000, b.Ms);
            Assert.Equal(BackRoomFxPlan.FlashSize, b.Size);
            Assert.Equal(new BurstLook(0.8, 334, Peripheral: true, PreviewV2: true), b.Look);
        }
        finally { s.FlashDuration = old; }
    }

    [Fact]
    public void HazeHoldsThePlayersStrengthAtTheRecipesFractionThenLetsGo()
    {
        var s = ConditioningControlPanel.CoreSettings.Current;
        var old = s.BrainDrainIntensity;
        try
        {
            s.BrainDrainIntensity = 60;
            var (fx, seen, clock) = Desktop();
            fx.BrainDrain(3000, BackRoomFxPlan.HazeLevel, melt: false);
            Assert.Equal(new[] { "hold" }, seen.Calls);
            Assert.Equal(0.3, seen.Drain.Single(), 6);
            Assert.Equal("braindrain", fx.DrainKind);
            clock.Advance(2999);
            Assert.DoesNotContain("release", seen.Calls);
            clock.Advance(1);
            Assert.Equal("release", seen.Calls.Last());
            Assert.Null(fx.DrainKind);
        }
        finally { s.BrainDrainIntensity = old; }
    }

    [Fact]
    public void MeltRampsFromNothingToItsPeakInTenthsThenLetsGo()
    {
        var (fx, seen, clock) = Desktop();
        fx.BrainDrain(1000, BackRoomFxPlan.MeltAlpha, melt: true);
        Assert.Equal(0.01, seen.Drain.Single(), 6);
        clock.Advance(500);
        Assert.Equal(5, seen.Calls.Count(c => c == "ramp"));
        Assert.Equal(0.5 * BackRoomFxPlan.MeltAlpha, seen.Drain.Last(), 6);
        clock.Advance(500);
        Assert.True(seen.Drain.Max() >= 0.9 * BackRoomFxPlan.MeltAlpha - 1e-6, "the ramp climbs to the peak by the step's end");
        Assert.Equal("release", seen.Calls.Last());
        fx.ReleaseBrainDrain();
        Assert.Single(seen.Calls, c => c == "release");
    }

    // WPF BackRoomFxServices.cs:284-301: the kind reaches ShowOverlaySustained, so the melt step is StartBrainDrainBlur(melt: true),
    // and a step of the other kind hides the held one first.
    [Fact]
    public void TheMeltStepHoldsTheMeltKindAndASwitchLetsTheHazeGoFirst()
    {
        var (fx, seen, _) = Desktop();
        fx.BrainDrain(5000, BackRoomFxPlan.HazeLevel, melt: false);
        fx.BrainDrain(5000, BackRoomFxPlan.MeltAlpha, melt: true);
        Assert.Equal(new[] { "braindrain", "braindrain_melt" }, seen.Kinds);
        Assert.Equal(new[] { "hold", "release", "hold" }, seen.Calls);
        fx.BrainDrain(5000, BackRoomFxPlan.MeltAlpha, melt: true);
        Assert.Equal(new[] { "hold", "release", "hold", "hold" }, seen.Calls);   // the same kind again re-holds, no release
    }

    [Fact]
    public void WashSitsOnTheRoomsScreenAndGifFromGrowsOutOfThePageRect()
    {
        var vp = new RoomViewport(false, new PxRect(2000, 100, 1600, 900), 1, 1.5);
        var (fx, seen, _) = Desktop(vp: vp);
        int shown = 0;
        fx.Wash(new FxRgb(255, 105, 180), 0.3, new BackRoomGif("g1", "https://ccp.assets/a.gif", 0, 0, "pool"), () => shown++);
        Assert.Equal(new PxRect(1920, 0, 2560, 1440), seen.Wash!.Value.Screen);
        Assert.Equal("C:/pics/a.gif", seen.Wash.Value.Path);
        Assert.Equal(1, shown);
        fx.Wash(new FxRgb(1, 2, 3), 0.3, null, () => { });
        Assert.Null(seen.Wash.Value.Screen);

        Assert.True(fx.GifFrom(new BackRoomGif("g2", "https://ccp.assets/a.gif", 400, 200, "pool"), new FxCssRect(100, 50, 80, 60), 3000, 1, 1, () => { }));
        var g = seen.GifFrom!.Value;
        Assert.Equal(2.0, g.Aspect);
        Assert.Equal(1, g.Target.ScreenIndex);
        Assert.Equal(new PxRect(2000 + 150, 100 + 75, 120, 90), g.Target.RectPx);
        Assert.Equal(4.0 / 3, (Desktop(vp: vp) is var d && d.Fx.GifFrom(new BackRoomGif("g3", "u", 0, 0, "pool"), null, 3000, 1, 1, () => { }) ? d.Seen.GifFrom!.Value.Aspect : 0), 6);

        var (none, noneSeen, _) = Desktop(picture: null);
        Assert.False(none.GifFrom(new BackRoomGif("g4", "https://example.com/x.webm", 0, 0, "online"), null, 3000, 1, 1, () => { }));
        Assert.Null(noneSeen.GifFrom);
    }

    [Fact]
    public void StopAllClearsEveryOverlayAndTakesBackOnlyItsOwnRecentFlashes()
    {
        var (fx, seen, clock) = Desktop();
        fx.FlashBurst(3, 1, 300);
        fx.BrainDrain(5000, 0.5, false);
        fx.StopAll();
        Assert.Equal(new[] { "hold", "release", "stop-wash", "stop-gif-from", "stop-spiral", "cancel-tunnel" }, seen.Calls);
        Assert.Same(seen.Burst!.Value.Owner, seen.StoppedBurst);

        var (late, lateSeen, lateClock) = Desktop();
        late.FlashBurst(3, 1, 300);
        lateClock.Advance(RoomDesktopFx.OwnershipMs);
        late.StopAll();
        Assert.Null(lateSeen.StoppedBurst);
        _ = clock;
    }

    // ---- the overlays, headless, with stills ---------------------------------------------------------------

    private static readonly FxScreenInfo[] OneScreen = { new(new PxRect(0, 0, 1280, 720), true) };

    private static async Task<T> Overlay<T>(Func<long, Task<T>> body)
    {
        EnsureApp();
        var (skip, screens, now) = (RoomOverlayWindow.SkipPlatformChecksForTests, RoomOverlayWindow.Screens, RoomOverlayWindow.Now);
        long clock = 10_000;
        RoomOverlayWindow.SkipPlatformChecksForTests = true;
        RoomOverlayWindow.Screens = () => OneScreen;
        RoomOverlayWindow.Now = () => clock;
        try { return await body(clock); }
        finally
        {
            RoomOverlayWindow.ResetForTests();
            Dispatcher.UIThread.RunJobs();
            (RoomOverlayWindow.SkipPlatformChecksForTests, RoomOverlayWindow.Screens, RoomOverlayWindow.Now) = (skip, screens, now);
        }
    }



    private static async Task Until(Func<bool> done, string what)
    {
        for (int i = 0; i < 500 && !done(); i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
        Assert.True(done(), what);
    }

    /// <summary>The overlay's own frame (transparent where it draws nothing) for the assertions; when asked, also a still
    /// of it over a mid-grey desktop, rendered with the window's background set to that grey so its alpha reads true.</summary>
    private static Bitmap Still(Window w, string name)
    {
        Dispatcher.UIThread.RunJobs();
        var frame = w.CaptureRenderedFrame()!;
        var dir = Environment.GetEnvironmentVariable("CCP_ROOMFX_PROOF_DIR");
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
            var background = w.Background;
            w.Background = new SolidColorBrush(Color.FromRgb(96, 104, 112));
            Dispatcher.UIThread.RunJobs();
            w.CaptureRenderedFrame()!.Save(Path.Combine(dir, name + ".png"));
            w.Background = background;
            Dispatcher.UIThread.RunJobs();
        }
        return frame;
    }

    private static uint Pixel(Bitmap b, int x, int y)
    {
        var buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(4);
        try
        {
            b.CopyPixels(new PixelRect(x, y, 1, 1), buf, 4, 4);
            return (uint)System.Runtime.InteropServices.Marshal.ReadInt32(buf);
        }
        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
    }

    [Fact]
    public Task WashDrawsItsColourAndThePictureOnTheRoomsScreen() => AvaloniaTestDispatcher.RunAsync(() => Overlay(async start =>
    {
        long now = start;
        RoomOverlayWindow.Now = () => now;
        int shown = 0;
        RoomWashOverlay.Show(new FxRgb(255, 80, 190), BackRoomFxPlan.WashPeak, RepoFile("Assets", "web", "backroom", "stations", "slot", "fallback", "gif0.webp"),
            OneScreen[0].BoundsPx, () => shown++);
        Dispatcher.UIThread.RunJobs();
        var w = RoomWashOverlay.Instance!;
        Assert.True(w.IsVisible);
        Assert.False(w.IsHitTestVisible);
        await Until(() => shown == 1, "the picture went on");
        now += 80;
        w.Tick();
        Assert.Equal(BackRoomFxPlan.WashPeak, w.FillAlpha, 3);
        Assert.True(w.PictureAlpha > 0.8, $"picture alpha {w.PictureAlpha}");
        var frame = Still(w, "wash");
        Assert.True((Pixel(frame, 640, 360) >> 24) > 0xC0, "the picture is drawn in the middle");
        Assert.InRange(Pixel(frame, 20, 20) >> 24, 0x60u, 0x80u);   // the wash: 0.42 of the colour at the edge
        now += 900;
        w.Tick();
        Assert.False(w.Active);
        Assert.False(w.IsFraming);
        return true;
    }));

    [Fact]
    public Task GifFromGrowsFromItsRectToCoverTheScreenAndDims() => AvaloniaTestDispatcher.RunAsync(() => Overlay(async start =>
    {
        long now = start;
        RoomOverlayWindow.Now = () => now;
        int shown = 0;
        var target = BackRoomOverlayMath.MapFrom(new FxCssRect(200, 120, 160, 120),
            new RoomViewport(false, new PxRect(160, 90, 960, 540), 1, 1), OneScreen);
        RoomGifFromOverlay.Show(RepoFile("Assets", "web", "backroom", "room", "assets", "ads", "dtrh.webp"), 4.0 / 3, target, 3000, 1, 1, () => shown++);
        Dispatcher.UIThread.RunJobs();
        var w = RoomGifFromOverlay.Instance!;
        await Until(() => shown == 1, "the growth started on its first frame");
        Assert.Equal(new Rect(360, 210, 160, 120), w.ImageRect);
        now += 350;
        w.Tick();
        Still(w, "gif-from-growing");
        now += 450;
        w.Tick();
        Assert.True(w.ImageRect.Width >= 1280 - 1, $"covers the screen: {w.ImageRect}");
        Assert.Equal(1, w.ImageAlpha, 3);
        Assert.Equal(BackRoomOverlayMath.DimAlpha, w.DimAlpha, 3);
        Still(w, "gif-from-full");
        now += 2200;
        w.Tick();
        Assert.False(w.Active);
        return true;
    }));

    [Fact]
    public Task AGifFromWhosePictureNeverDecodesNeverShows() => AvaloniaTestDispatcher.RunAsync(() => Overlay(async start =>
    {
        long now = start;
        RoomOverlayWindow.Now = () => now;
        int shown = 0;
        var bad = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".gif");
        File.WriteAllBytes(bad, new byte[] { 1, 2, 3 });
        try
        {
            RoomGifFromOverlay.Show(bad, 4.0 / 3, BackRoomOverlayMath.MapFrom(null, null, OneScreen), 3000, 1, 1, () => shown++);
            Dispatcher.UIThread.RunJobs();
            var w = RoomGifFromOverlay.Instance!;
            await Until(() => !w.Active, "a failed decode clears it");
            Assert.Equal(0, shown);
            Assert.Equal(0, w.ImageAlpha);
        }
        finally { File.Delete(bad); }
        return true;
    }));

    [Fact]
    public Task TunnelDarkensTheEdgesAndKeepsTheCentreClear() => AvaloniaTestDispatcher.RunAsync(() => Overlay(start =>
    {
        long now = start;
        RoomOverlayWindow.Now = () => now;
        RoomTunnelOverlay.Set(0);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(RoomTunnelOverlay.Instance);   // nothing to draw opens nothing
        RoomTunnelOverlay.Set(1);
        Dispatcher.UIThread.RunJobs();
        var w = RoomTunnelOverlay.Instance!;
        for (int i = 0; i < 40; i++) { now += 33; RoomTunnelOverlay.Set(1); Dispatcher.UIThread.RunJobs(); w.Tick(); }
        Assert.True(w.Level > 0.6, $"level {w.Level}");
        var frame = Still(w, "tunnel");
        Assert.True((Pixel(frame, 2, 2) >> 24) > 0xA0, "the corner is dark");
        Assert.True((Pixel(frame, 640, 360) >> 24) < 0x08, "the centre stays clear");
        RoomTunnelOverlay.Cancel();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, w.Level);
        Assert.All(w.Vignettes, v => Assert.Equal(0, v.Opacity));
        return Task.FromResult(true);
    }));

    [Fact]
    public Task LoomSpiralBloomsOnEveryScreenAndAReplacementFadesTheOldOneOut() => AvaloniaTestDispatcher.RunAsync(() => Overlay(async start =>
    {
        long now = start;
        RoomOverlayWindow.Now = () => now;
        var spiral = RepoFile("Assets", "web", "backroom", "shared", "hypno", "spirals", "screen.gif");
        RoomLoomSpiralOverlay.Show(spiral, 6000, 0.7, false);
        Dispatcher.UIThread.RunJobs();
        var w = RoomLoomSpiralOverlay.Instance!;
        await Until(() => w.Layers.Any(l => l.StartedAt != 0), "the weave decoded");
        var first = w.Layers.Single(l => l.Active);
        Assert.Single(first.Images);
        Assert.NotNull(first.Images[0].Source);
        now += 1250;
        w.Tick();
        Assert.Equal(0.7, first.Root.Opacity, 3);
        Still(w, "loom-spiral");
        RoomLoomSpiralOverlay.Show(spiral, 6000, 0.5, true);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, w.Layers.Count(l => l.Active));
        Assert.NotNull(first.ReleasedAt);
        now += 250;
        w.Tick();
        Assert.InRange(first.Root.Opacity, 0.3, 0.4);
        now += 300;
        w.Tick();
        Assert.False(first.Active);
        RoomLoomSpiralOverlay.Stop();
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(w.Layers, l => l.Active);
        return true;
    }));

    [Fact]
    public Task PanicClosesEveryOverlayAtOnce() => AvaloniaTestDispatcher.RunAsync(() => Overlay(async start =>
    {
        long now = start;
        RoomOverlayWindow.Now = () => now;
        RoomWashOverlay.Show(new FxRgb(10, 10, 10), 0.3, null, null);
        RoomTunnelOverlay.Set(0.8);
        RoomLoomSpiralOverlay.Show(RepoFile("Assets", "web", "backroom", "shared", "hypno", "spirals", "wake.gif"), 6000, 0.7, false);
        Dispatcher.UIThread.RunJobs();
        var windows = new Window[] { RoomWashOverlay.Instance!, RoomTunnelOverlay.Instance!, RoomLoomSpiralOverlay.Instance! };
        Assert.All(windows, x => Assert.True(x.IsVisible));
        var panic = ConditioningControlPanel.Avalonia.Views.Windows.PanicSurfaces.All.Single(s => s.Id == "backroom-overlays");
        panic.Stop(null);
        Dispatcher.UIThread.RunJobs();
        Assert.All(windows, x => Assert.False(x.IsVisible));
        Assert.Null(RoomWashOverlay.Instance);
        Assert.Null(RoomTunnelOverlay.Instance);
        Assert.Null(RoomLoomSpiralOverlay.Instance);
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();   // a late decode lands on a closed window and draws nothing
        return true;
    }));

    [Fact]
    public Task NoCompositedOverlayMeansNoWindow() => AvaloniaTestDispatcher.RunAsync(() => Overlay(start =>
    {
        RoomOverlayWindow.SkipPlatformChecksForTests = false;
        if (RoomOverlayWindow.CanShow) return Task.FromResult(true);   // a desktop with a compositor: nothing to prove here
        RoomWashOverlay.Show(new FxRgb(10, 10, 10), 0.3, null, null);
        RoomTunnelOverlay.Set(1);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(RoomWashOverlay.Instance);
        Assert.Null(RoomTunnelOverlay.Instance);
        return Task.FromResult(true);
    }));

    [Fact]
    public Task TheAuthoredBurstShowsDistinctPicturesInThePeripheralLaneAtItsOwnAlphaAndGap() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureApp();
        var s = ConditioningControlPanel.CoreSettings.Current;
        var saved = (FlashOverlay.OverlaysAvailable, FlashOverlay.Present, FlashOverlay.VoiceLead, FlashOverlay.After,
            ConditioningControlPanel.CorePaths.EffectiveAssetsProvider, s.FlashClickable, s.MediaSource, s.FlashOpacity, s.FlashDuration);
        var root = Directory.CreateTempSubdirectory("room-burst-").FullName;
        var host = new Window { Width = 400, Height = 300 };
        var presented = new List<(FlashOverlayWindow Window, PixelRect Rect, bool Clickable)>();
        var gaps = new List<TimeSpan>();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "images"));
            foreach (var name in new[] { "gif0.webp", "gif1.webp", "gif2.webp", "gif3.webp" })
                File.Copy(RepoFile("Assets", "web", "backroom", "stations", "slot", "fallback", name), Path.Combine(root, "images", name));
            foreach (var name in new[] { "dtrh.webp", "arcademy.webp" })
                File.Copy(RepoFile("Assets", "web", "backroom", "room", "assets", "ads", name), Path.Combine(root, "images", name));
            ConditioningControlPanel.CorePaths.EffectiveAssetsProvider = () => root;
            s.FlashClickable = false; s.MediaSource = "local"; s.FlashOpacity = 30; s.FlashDuration = 5;
            FlashOverlay.CloseAll(final: false);
            host.Show();
            FlashOverlay.OverlaysAvailable = () => true;
            FlashOverlay.VoiceLead = () => Task.CompletedTask;
            FlashOverlay.After = (then, delay) => { gaps.Add(delay); then(); };
            FlashOverlay.Present = (w, rect, clickable) =>
            {
                w.Position = rect.Position; w.Width = rect.Width; w.Height = rect.Height;
                presented.Add((w, rect, clickable));
                return true;
            };
            var owner = new CancellationTokenSource();
            FlashOverlay.TriggerOwned(host, 5, 5000, BackRoomFxPlan.FlashSize, false, owner, suppressHaptic: true, look: new BurstLook(0.9, 334, true, true));
            await Until(() => presented.Count >= 5 || !FlashOverlay.IsBusy && presented.Count > 0, "the burst spawned");
            await Task.Delay(50);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(5, presented.Count);
            Assert.Equal(new[] { 0, 334, 668, 1002, 1336 }, gaps.Take(5).Select(g => (int)g.TotalMilliseconds));
            Assert.Equal(5, presented.Select(p => p.Window.SourcePath).Distinct().Count());   // never the same picture twice
            var screen = host.Screens.All[0].Bounds;
            foreach (var (w, rect, clickable) in presented)
            {
                Assert.True(w.PreviewV2);
                Assert.False(w.IsNatasha);
                Assert.Equal(FlashOverlay.MouseClickable(s, true), clickable);   // a preview takes the mouse whatever FlashClickable says
                double cx = rect.X + rect.Width / 2.0 - screen.X;
                bool portrait = screen.Height > screen.Width;
                if (!portrait) Assert.True(Math.Abs(cx - screen.Width * .21) <= rect.Width || Math.Abs(cx - screen.Width * .79) <= rect.Width, $"rect {rect} on {screen}");
            }
            var dir = Environment.GetEnvironmentVariable("CCP_ROOMFX_PROOF_DIR");
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
                double k = 1280.0 / screen.Width;
                using var desk = new RenderTargetBitmap(new PixelSize(1280, (int)(screen.Height * k)));
                using (var dc = desk.CreateDrawingContext())
                {
                    dc.FillRectangle(new SolidColorBrush(Color.FromRgb(96, 104, 112)), new Rect(0, 0, 1280, screen.Height * k));
                    dc.FillRectangle(new SolidColorBrush(Color.FromRgb(140, 150, 160)), new Rect(1280 * .3, screen.Height * k * .2, 1280 * .4, screen.Height * k * .55));
                    foreach (var (w, rect, _) in presented)
                    {
                        Dispatcher.UIThread.RunJobs();
                        var frame = w.CaptureRenderedFrame();
                        if (frame == null) continue;
                        using (dc.PushOpacity(0.9))
                            dc.DrawImage(frame, new Rect((rect.X - screen.X) * k, (rect.Y - screen.Y) * k, rect.Width * k, rect.Height * k));
                    }
                }
                desk.Save(Path.Combine(dir, "flash-burst.png"));
            }
            FlashOverlay.StopOwned(owner);
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(FlashOverlay.Active, a => presented.Any(p => ReferenceEquals(p.Window, a.Window)));
        }
        finally
        {
            FlashOverlay.CloseAll(final: false);
            host.Close();
            (FlashOverlay.OverlaysAvailable, FlashOverlay.Present, FlashOverlay.VoiceLead, FlashOverlay.After,
                ConditioningControlPanel.CorePaths.EffectiveAssetsProvider, s.FlashClickable, s.MediaSource, s.FlashOpacity, s.FlashDuration) = saved;
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    });

    [Fact]
    public Task HazeAndMeltDrawTheDrainVeilAndReleaseClosesIt() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureApp();
        var saved = (BubblePayloadHost.SkipPlatformChecksForTests, BubblePayloadHost.UserDrainUp);
        var host = new Window { Width = 400, Height = 300 };
        try
        {
            BubblePayloadHost.SkipPlatformChecksForTests = true;
            BubblePayloadHost.UserDrainUp = () => false;
            host.Show();
            var fx = new RoomDesktopFx(host, _ => null, () => null, new Clock());
            fx.BrainDrain(4000, BackRoomFxPlan.HazeLevel, melt: false);
            Dispatcher.UIThread.RunJobs();
            Assert.True(BubblePayloadHost.MeltActive);
            var veil = BubblePayloadHost.Melt[0];
            Still(veil, "haze");
            fx.BrainDrain(4000, BackRoomFxPlan.MeltAlpha, melt: true);   // WPF :287 lets the haze go, then holds the melt
            Dispatcher.UIThread.RunJobs();
            Assert.True(BubblePayloadHost.MeltActive);
            veil = BubblePayloadHost.Melt[0];
            BubblePayloadHost.DeeperDrainRamp(BackRoomFxPlan.MeltAlpha);
            Still(veil, "melt-peak");
            fx.ReleaseBrainDrain();
            Dispatcher.UIThread.RunJobs();
            Assert.False(BubblePayloadHost.MeltActive);
            await Task.CompletedTask;
        }
        finally
        {
            BubblePayloadHost.Stop();
            host.Close();
            (BubblePayloadHost.SkipPlatformChecksForTests, BubblePayloadHost.UserDrainUp) = saved;
        }
    });
}
