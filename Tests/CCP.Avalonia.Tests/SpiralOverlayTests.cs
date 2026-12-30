using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Newtonsoft.Json;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The spiral overlay (WPF OverlayService spiral region): the #722 opacity curve, the #572
/// frame budget, the decode, start/stop with the engine, panic, the card's slider, and the settings.</summary>
public sealed class SpiralOverlayTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(2500, 2)]
    [InlineData(-5, 0)]
    public void TimedSpiralFiresDeskMoment(int duration, int seconds) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var previous = SpiralOverlay.EmiMoment;
        string? actual = null;
        object? context = null;
        try
        {
            SpiralOverlay.EmiMoment = (name, value) => { actual = name; context = value; };
            SpiralOverlay.ShowTimed(new Window(), duration, 0.5);
            Assert.Equal("overlaySpiralUp", actual);
            var fields = Newtonsoft.Json.Linq.JObject.FromObject(context!);
            Assert.Equal("spiral", (string?)fields["channel"]);
            Assert.Equal(seconds, (int?)fields["n"]);
        }
        finally { SpiralOverlay.CloseAll(); SpiralOverlay.EmiMoment = previous; }
    });

    // 4x4, three frames (red, green, blue), 30 ms each, looping - made with PIL.
    private const string TinyGif =
        "R0lGODlhBAAEAIEAAP8AAAAAAAAAAAAAACH/C05FVFNDQVBFMi4wAwEAAAAh+QQAAwAAACwAAAAABAAEAAAICQABCBxIsCCAgAAh+QQBAwABACwAAAAABAAEAIEA/wAAAAAAAAAAAAAICQABCBxIsCCAgAAh+QQBAwABACwAAAAABAAEAIEAAP8AAAAAAAAAAAAICQABCBxIsCCAgAA7";

    [Fact]
    public async Task WarmCacheShowsFirstSpiralWithoutAnotherDecode()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-warm-spiral-").FullName;
        var gif = Path.Combine(dir, "tiny.gif");
        File.WriteAllBytes(gif, Convert.FromBase64String(TinyGif));
        try
        {
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (Application.Current is null)
                    AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                        .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                var s = CoreSettings.Current;
                var saved = (s.SpiralEnabled, s.SpiralPath, s.SpiralRandomize, CoreSession.IsEngineRunningProvider,
                    SpiralOverlay.SkipPlatformChecksForTests);
                var host = new Window();
                try
                {
                    if (SpiralOverlay.Decoding is { } prior) await prior;
                    SpiralOverlay.Stop();
                    s.SpiralEnabled = true; s.SpiralPath = gif; s.SpiralRandomize = false;
                    CoreSession.IsEngineRunningProvider = () => true;
                    SpiralOverlay.SkipPlatformChecksForTests = true;
                    SpiralOverlay.WarmCache();
                    var pending = SpiralOverlay.Decoding;
                    Assert.NotNull(pending);
                    SpiralOverlay.Stop();   // WPF keeps a warm-up across a stop
                    await pending;
                    Assert.False(SpiralOverlay.IsShowing);
                    host.Show();
                    SpiralOverlay.Refresh(host);
                    Assert.True(SpiralOverlay.IsShowing);
                    Assert.Null(SpiralOverlay.Decoding);
                }
                finally
                {
                    SpiralOverlay.Stop(); host.Close();
                    (s.SpiralEnabled, s.SpiralPath, s.SpiralRandomize, CoreSession.IsEngineRunningProvider,
                        SpiralOverlay.SkipPlatformChecksForTests) = saved;
                }
            });
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task WarmCacheWarmsAnimatedWebpAndSkipsStaticWebp()
    {
        const string stillWebp = "UklGRjwAAABXRUJQVlA4IDAAAADQAQCdASoCAAIAAUAmJaACdLoB+AADsAD+8ut//NgVzXPv9//S4P0uD9Lg/9KQAAA=";
        const string animWebp = "UklGRsQAAABXRUJQVlA4WAoAAAACAAAAAQAAAQAAQU5JTQYAAAAAAAAAAABBTk1GSgAAAAAAAAAAAAEAAAEAAGQAAAJWUDggMgAAADABAJ0BKgIAAgABQCYloAADcAD+8ut///mwP/bz/wR6Af//0uD//pcH//S4P/SkAAAAQU5NRkYAAAAAAAAAAAABAAABAABkAAAAVlA4IC4AAAA0AQCdASoCAAIAAAAmJaAAA3AA/vtV4///S4P/+lwf/9Lg/9Lg//rV5Vesq6AA";
        var dir = Directory.CreateTempSubdirectory("ccp-warm-webp-").FullName;
        var anim = Path.Combine(dir, "anim.webp");
        var still = Path.Combine(dir, "still.webp");
        File.WriteAllBytes(anim, Convert.FromBase64String(animWebp));
        File.WriteAllBytes(still, Convert.FromBase64String(stillWebp));
        try
        {
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (Application.Current is null)
                    AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                        .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                var s = CoreSettings.Current;
                var saved = (s.SpiralEnabled, s.SpiralPath, s.SpiralRandomize, CoreSession.IsEngineRunningProvider,
                    SpiralOverlay.SkipPlatformChecksForTests);
                var host = new Window();
                try
                {
                    if (SpiralOverlay.Decoding is { } prior) await prior;
                    SpiralOverlay.Stop();
                    s.SpiralEnabled = true; s.SpiralRandomize = false;
                    CoreSession.IsEngineRunningProvider = () => true;
                    SpiralOverlay.SkipPlatformChecksForTests = true;

                    // Static webp is skipped during warm-up without failing source
                    s.SpiralPath = still;
                    SpiralOverlay.WarmCache();
                    if (SpiralOverlay.Decoding is { } stillTask) await stillTask;
                    host.Show();
                    SpiralOverlay.Refresh(host);
                    if (SpiralOverlay.Decoding is { } stillRefresh) await stillRefresh;
                    Assert.True(SpiralOverlay.IsShowing);
                    Assert.False(SpiralOverlay.IsAnimating);

                    SpiralOverlay.CloseAll();
                    // Animated webp warms off-thread and shows immediately on Refresh
                    s.SpiralPath = anim;
                    SpiralOverlay.WarmCache();
                    var pending = SpiralOverlay.Decoding;
                    Assert.NotNull(pending);
                    await pending;
                    SpiralOverlay.Refresh(host);
                    Assert.True(SpiralOverlay.IsShowing);
                    Assert.True(SpiralOverlay.IsAnimating);
                    Assert.Null(SpiralOverlay.Decoding);
                }
                finally
                {
                    SpiralOverlay.CloseAll();
                    host.Close();
                    (s.SpiralEnabled, s.SpiralPath, s.SpiralRandomize, CoreSession.IsEngineRunningProvider,
                        SpiralOverlay.SkipPlatformChecksForTests) = saved;
                }
            });
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task DecodeFinishingAfterStopDoesNotRefresh()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-late-spiral-").FullName;
        var gif = Path.Combine(dir, "tiny.gif");
        File.WriteAllBytes(gif, Convert.FromBase64String(TinyGif));
        try
        {
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (Application.Current is null)
                    AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                        .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                var s = CoreSettings.Current;
                var saved = (s.SpiralEnabled, s.SpiralPath, s.SpiralRandomize, CoreSession.IsEngineRunningProvider,
                    SpiralOverlay.SkipPlatformChecksForTests);
                try
                {
                    // As StaleDecodeCannotDisposeFramesShownAfterRestart: settle any decode another class left
                    // running, and pass the compositor gate itself (a Linux runner has none, so the decode
                    // only started when a parallel class happened to leave the seam on).
                    if (SpiralOverlay.Decoding is { } prior) await prior;
                    SpiralOverlay.Stop();
                    s.SpiralEnabled = true; s.SpiralPath = gif; s.SpiralRandomize = false;
                    CoreSession.IsEngineRunningProvider = () => true;
                    SpiralOverlay.SkipPlatformChecksForTests = true;
                    var host = new Window();
                    SpiralOverlay.Refresh(host);
                    var pending = SpiralOverlay.Decoding;
                    Assert.NotNull(pending);
                    SpiralOverlay.Stop();
                    var refreshes = SpiralOverlay.Refreshes;
                    await pending;
                    Assert.Equal(refreshes, SpiralOverlay.Refreshes);
                }
                finally
                {
                    SpiralOverlay.Stop();
                    (s.SpiralEnabled, s.SpiralPath, s.SpiralRandomize, CoreSession.IsEngineRunningProvider,
                        SpiralOverlay.SkipPlatformChecksForTests) = saved;
                }
            });
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task StaleDecodeCannotDisposeFramesShownAfterRestart()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-spiral-restart-").FullName;
        var a = Path.Combine(dir, "a.gif");
        var b = Path.Combine(dir, "b.gif");
        File.WriteAllBytes(a, Convert.FromBase64String(TinyGif));
        File.Copy(a, b);
        try
        {
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (Application.Current is null)
                    AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                        .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                var s = CoreSettings.Current;
                var saved = (s.SpiralEnabled, s.SpiralPath, s.SpiralRandomize, CoreSession.IsEngineRunningProvider,
                    SpiralOverlay.SkipPlatformChecksForTests);
                var host = new Window();
                try
                {
                    if (SpiralOverlay.Decoding is { } prior) await prior;
                    SpiralOverlay.Stop();
                    s.SpiralEnabled = true; s.SpiralRandomize = false; s.SpiralPath = a;
                    CoreSession.IsEngineRunningProvider = () => true;
                    SpiralOverlay.SkipPlatformChecksForTests = true;
                    host.Show();
                    SpiralOverlay.Refresh(host);
                    if (SpiralOverlay.Decoding is { } first) await first;
                    Assert.True(SpiralOverlay.IsShowing);
                    var frame = Assert.IsType<global::Avalonia.Media.Imaging.Bitmap>(SpiralOverlay.Shown[0].Spiral.Source);

                    s.SpiralPath = b;
                    SpiralOverlay.Refresh(host);
                    var pending = SpiralOverlay.Decoding;
                    Assert.NotNull(pending);
                    SpiralOverlay.Stop();
                    s.SpiralPath = a;
                    SpiralOverlay.Refresh(host);
                    Assert.Same(frame, SpiralOverlay.Shown[0].Spiral.Source);
                    await pending;
                    Assert.True(SpiralOverlay.IsShowing);
                    Assert.Same(frame, SpiralOverlay.Shown[0].Spiral.Source);
                    using var output = new MemoryStream();
                    frame.Save(output); // a disposed frame cannot be drawn or saved
                    Assert.True(output.Length > 0);
                }
                finally
                {
                    SpiralOverlay.Stop();
                    host.Close();
                    (s.SpiralEnabled, s.SpiralPath, s.SpiralRandomize, CoreSession.IsEngineRunningProvider,
                        SpiralOverlay.SkipPlatformChecksForTests) = saved;
                }
            });
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(0.3, 0.03)]     // bottom half: the old flat tenth, unchanged
    [InlineData(0.5, 0.05)]
    [InlineData(0.75, 0.325)]   // top half climbs at 1.1
    [InlineData(1.0, 0.6)]      // 100% paints 0.6, not 0.1
    [InlineData(2.0, 0.6)]
    [InlineData(double.NaN, 0.0)]
    public void Opacity_curve_matches_wpf_722(double slider, double painted)
        => Assert.Equal(painted, SpiralFrames.Paint(slider), 10);

    [Fact]
    public void Frame_plan_caps_size_frames_and_scales_the_delay()
    {
        Assert.Equal((1280, 853, 32, 1, 30), SpiralFrames.Plan(2400, 1600, 32, 30));     // the shipped spiral
        Assert.Equal((1280, 853, 72, 2, 20), SpiralFrames.Plan(2400, 1600, 120, 10));    // 300 MB budget -> stride 2; 10 ms kept
        Assert.Equal((1280, 853, 72, 2, 200), SpiralFrames.Plan(2400, 1600, 120, 0));    // corrupt 0 ms -> 100 x stride 2
        Assert.Equal((4, 4, 3, 1, 30), SpiralFrames.Plan(4, 4, 3, 30));
    }

    private static byte[] MakeGifWithDelaysCs(params int[] delaysCs)
    {
        var ms = new MemoryStream();
        void W(params byte[] b) => ms.Write(b, 0, b.Length);
        void W16(ushort v) { ms.WriteByte((byte)(v & 0xFF)); ms.WriteByte((byte)(v >> 8)); }
        W(0x47, 0x49, 0x46, 0x38, 0x39, 0x61);
        W16(2); W16(2);
        W(0x80, 0x00, 0x00); // 2-entry GCT
        W(255, 0, 0, 0, 255, 0);
        W(0x21, 0xFF, 0x0B);
        W(System.Text.Encoding.ASCII.GetBytes("NETSCAPE2.0"));
        W(0x03, 0x01, 0x00, 0x00, 0x00);
        foreach (var cs in delaysCs)
        {
            W(0x21, 0xF9, 0x04, 0x04);
            W16((ushort)cs);
            W(0x00, 0x00);
            W(0x2C); W16(0); W16(0); W16(2); W16(2); W(0x00);
            W(0x02, 0x03, 0x04, 0x00, 0x05, 0x00); // minimal LZW 2x2 solid color 0 (Clear=4, 0,0,0,0, EOI=5)
        }
        W(0x3B);
        return ms.ToArray();
    }

    [Fact]
    public async Task Decode_normalizes_short_delays_and_averages_all_visited_frames()
    {
        await EnsurePlatform();
        var dir = Directory.CreateTempSubdirectory("ccp-spiral-timing-").FullName;
        try
        {
            // Valid 10 ms (1 cs) stays 10 ms, while corrupt 0 ms normalizes to 100 ms: (10 + 100 + 10) / 3 = 40 ms
            var shortGif = Path.Combine(dir, "short.gif");
            File.WriteAllBytes(shortGif, MakeGifWithDelaysCs(1, 0, 1));
            var (shortFrames, shortDelay) = SpiralOverlay.Decode(shortGif);
            try
            {
                Assert.Equal(3, shortFrames.Count);
                Assert.Equal(TimeSpan.FromMilliseconds(40), shortDelay);
            }
            finally { foreach (var f in shortFrames) f.Dispose(); }

            // All corrupt 0 ms frames normalize to 100 ms
            var zeroGif = Path.Combine(dir, "zero.gif");
            File.WriteAllBytes(zeroGif, MakeGifWithDelaysCs(0, 0, 0));
            var (zeroFrames, zeroDelay) = SpiralOverlay.Decode(zeroGif);
            try
            {
                Assert.Equal(3, zeroFrames.Count);
                Assert.Equal(TimeSpan.FromMilliseconds(100), zeroDelay);
            }
            finally { foreach (var f in zeroFrames) f.Dispose(); }

            // Fast 16 ms animated WebP keeps its 16 ms delay
            const string twoFrameWebpBase64 = "UklGRsQAAABXRUJQVlA4WAoAAAACAAAAAQAAAQAAQU5JTQYAAAAAAAAAAABBTk1GSgAAAAAAAAAAAAEAAAEAAGQAAAJWUDggMgAAADABAJ0BKgIAAgABQCYloAADcAD+8ut///mwP/bz/wR6Af//0uD//pcH//S4P/SkAAAAQU5NRkYAAAAAAAAAAAABAAABAABkAAAAVlA4IC4AAAA0AQCdASoCAAIAAAAmJaAAA3AA/vtV4///S4P/+lwf/9Lg/9Lg//rV5Vesq6AA";
            var webpBytes = Convert.FromBase64String(twoFrameWebpBase64);
            for (int idx = 0; idx + 22 < webpBytes.Length; idx++)
            {
                if (webpBytes[idx] == 'A' && webpBytes[idx + 1] == 'N' && webpBytes[idx + 2] == 'M' && webpBytes[idx + 3] == 'F')
                {
                    webpBytes[idx + 20] = 16;
                    webpBytes[idx + 21] = 0;
                    webpBytes[idx + 22] = 0;
                }
            }
            var fastWebp = Path.Combine(dir, "fast.webp");
            File.WriteAllBytes(fastWebp, webpBytes);
            var (webpFrames, webpDelay) = SpiralOverlay.Decode(fastWebp);
            try
            {
                Assert.Equal(2, webpFrames.Count);
                Assert.Equal(TimeSpan.FromMilliseconds(16), webpDelay);
            }
            finally { foreach (var f in webpFrames) f.Dispose(); }

            // Strided decode (4 frames -> maxFrames 2, step 2) with alternating 50 ms / 450 ms holds:
            // without frameDurations it visits i=0,1,2 -> (50+450+50)/3 * 2 = 366.67 ms (not 50*2=100 ms);
            // with frameDurations it visits all 4 frames -> [500 ms, 500 ms] and 500 ms average delay.
            var unevenGif = Path.Combine(dir, "uneven.gif");
            File.WriteAllBytes(unevenGif, MakeGifWithDelaysCs(5, 45, 5, 45));
            var (unevenFrames, unevenDelay) = SpiralOverlay.Decode(unevenGif, maxFrames: 2, averageFrameDelay: true);
            try
            {
                Assert.Equal(2, unevenFrames.Count);
                Assert.InRange(unevenDelay.TotalMilliseconds, 366.0, 367.0);
            }
            finally { foreach (var f in unevenFrames) f.Dispose(); }

            var durations = new List<TimeSpan>();
            var (timedFrames, timedDelay) = SpiralOverlay.Decode(unevenGif, maxFrames: 2, frameDurations: durations, averageFrameDelay: true);
            try
            {
                Assert.Equal(2, timedFrames.Count);
                Assert.Equal(new[] { TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(500) }, durations);
                Assert.Equal(TimeSpan.FromMilliseconds(500), timedDelay);
            }
            finally { foreach (var f in timedFrames) f.Dispose(); }
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Engine_start_shows_and_animates_panic_and_stop_clear_it_and_the_slider_repaints()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-spiral-").FullName;
        var gif = Path.Combine(dir, "tiny.gif");
        File.WriteAllBytes(gif, Convert.FromBase64String(TinyGif));
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var s = CoreSettings.Current;
            var saved = (s.SpiralEnabled, s.SpiralPath, s.SpiralOpacity, s.SpiralTargetMonitor, s.PanicKeyEnabled, s.PanicKey);
            var provider = CoreSession.IsEngineRunningProvider;
            var shell = new MainShellWindow();
            var card = new SpiralFeatureControl();
            var cardHost = new Window { Content = card };
            shell.Show();
            try
            {
                CoreSession.IsEngineRunningProvider = () => CoreEngine.IsRunning;
                CoreEngine.StoppedHook = shell.OnEngineStopped;
                SpiralOverlay.SkipPlatformChecksForTests = true;
                await Settle();   // P02: an earlier test's decode still in flight would swallow this test's first one
                (s.SpiralEnabled, s.SpiralPath, s.SpiralOpacity, s.SpiralTargetMonitor) = (true, gif, 40, -1);
                (s.PanicKeyEnabled, s.PanicKey) = (true, "F8");

                // Armed but the engine is off: nothing on screen, nothing ticking (WPF RefreshOverlays).
                SpiralOverlay.Refresh(shell);
                Assert.False(SpiralOverlay.IsShowing || SpiralOverlay.IsAnimating);

                // Start: the decode lands off-thread, then the windows come up and the clock runs.
                shell.StartEngine();
                await Settle();
                Assert.True(SpiralOverlay.IsShowing, Why());
                Assert.True(SpiralOverlay.IsAnimating, Why());
                Assert.Equal(TimeSpan.FromMilliseconds(30), SpiralOverlay.FrameDelay);
                Assert.Equal(SpiralFrames.Paint(0.4), SpiralOverlay.Shown[0].Spiral.Opacity, 10);
                var first = SpiralOverlay.Shown[0].Spiral.Source;
                SpiralOverlay.Tick();
                Assert.Equal(1, SpiralOverlay.FrameIndex);
                Assert.NotSame(first, SpiralOverlay.Shown[0].Spiral.Source);

                // Frame cost: a tick swaps a cached bitmap, so it stays cheap and allocates little.
                var alloc = GC.GetAllocatedBytesForCurrentThread();
                var sw = Stopwatch.StartNew();
                for (var i = 0; i < 1000; i++) SpiralOverlay.Tick();
                sw.Stop();
                var perTick = (GC.GetAllocatedBytesForCurrentThread() - alloc) / 1000.0;
                output.WriteLine($"spiral tick: {sw.Elapsed.TotalMilliseconds / 1000 * 1000:F2} us, {perTick:F0} B");
                Assert.True(perTick < 4096, $"{perTick} B per tick");

                // The card's slider repaints the live overlay through the curve.
                cardHost.Show();
                card.FindControl<Slider>("SliderOpacity")!.Value = 80;
                Assert.Equal(80, s.SpiralOpacity);
                Assert.Equal(SpiralFrames.Paint(0.8), SpiralOverlay.Shown[0].Spiral.Opacity, 10);

                // Panic: windows and clock gone; the saved flag is untouched.
                shell.HandlePanicKeyPress(new DateTime(2026, 1, 1, 12, 0, 0));
                Assert.False(SpiralOverlay.IsShowing || SpiralOverlay.IsAnimating);
                Assert.True(s.SpiralEnabled);

                // Restart reuses the cached frames at once; Stop clears it again.
                shell.StartEngine();
                Assert.True(SpiralOverlay.IsShowing && SpiralOverlay.IsAnimating);
                MainShellWindow.StopEngine();
                Assert.False(SpiralOverlay.IsShowing || SpiralOverlay.IsAnimating);
            }
            finally
            {
                CoreEngine.StoppedHook = null;
                CoreEngine.Stop();
                SpiralOverlay.CloseAll();
                SpiralOverlay.SkipPlatformChecksForTests = false;
                CoreSession.IsEngineRunningProvider = provider;
                (s.SpiralEnabled, s.SpiralPath, s.SpiralOpacity, s.SpiralTargetMonitor, s.PanicKeyEnabled, s.PanicKey) = saved;
                cardHost.Close();
                shell.Close();
                Directory.Delete(dir, true);
            }
        });
    }

    [Fact]
    public async Task Corner_gif_decode_logs_only_the_extension_not_the_content_path()
    {
        await EnsurePlatform();
        var dir = Directory.CreateTempSubdirectory("ccp-private-corner-").FullName;
        var path = Path.Combine(dir, "private-scrolller-post.gif");
        File.WriteAllBytes(path, Convert.FromBase64String(TinyGif));
        var sink = new DecodeLogCapture();
        var previous = Serilog.Log.Logger;
        using var logger = new Serilog.LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        try
        {
            Serilog.Log.Logger = logger;
            var (frames, _) = SpiralOverlay.Decode(path, fitLongSide: 2);
            try
            {
                Assert.Equal(3, frames.Count);
                var decoded = Assert.Single(sink.Events, e => e.MessageTemplate.Text.StartsWith("Spiral: decoded"));
                Assert.Equal("file .gif", Assert.IsType<Serilog.Events.ScalarValue>(decoded.Properties["Path"]).Value);
                foreach (var e in sink.Events)
                {
                    Assert.DoesNotContain(path, e.RenderMessage());
                    Assert.DoesNotContain("private-scrolller-post", e.RenderMessage());
                }
            }
            finally { foreach (var frame in frames) frame.Dispose(); }
        }
        finally { Serilog.Log.Logger = previous; Directory.Delete(dir, true); }
    }

    private sealed class DecodeLogCapture : Serilog.Core.ILogEventSink
    {
        internal readonly System.Collections.Concurrent.ConcurrentQueue<Serilog.Events.LogEvent> Events = new();
        public void Emit(Serilog.Events.LogEvent e) => Events.Enqueue(e);
    }

    [Fact]
    public async Task The_shipped_spiral_is_linked_and_decodes_to_the_planned_frames()
    {
        await EnsurePlatform();   // Bitmap needs the render platform; do not rely on test order (P02)
        var path = Path.Combine(AppContext.BaseDirectory, "Resources", "spiral.gif");
        var sw = Stopwatch.StartNew();
        var (frames, delay) = SpiralOverlay.Decode(path);
        output.WriteLine($"spiral decode: {sw.ElapsedMilliseconds} ms");
        try
        {
            Assert.Equal(32, frames.Count);
            Assert.Equal(new PixelSize(1280, 853), frames[0].PixelSize);
            Assert.Equal(TimeSpan.FromMilliseconds(30), delay);
        }
        finally { foreach (var f in frames) f.Dispose(); }
    }

    private static Task EnsurePlatform() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        return Task.CompletedTask;
    });

    // 8x8 red; frame 1 a green 2x2 patch with "restore previous" disposal; frame 2 a 2x2 patch on top. PIL-made.
    private const string RestorePreviousGif =
        "R0lGODlhCAAIAIEAAP8AAAAAAAAAAAAAACH/C05FVFNDQVBFMi4wAwEAAAAh+QQEAwAAACwAAAAACAAIAAAIDwABCBxIsKDBgwgTKkwYEAAh+QQNAwACACwAAAAAAgACAIEA/wD/AAAAAAAAAAAIBgABCAQQEAAh+QQFAwACACwAAAAAAgACAIH/AAAAAP8AAAAAAAAIBgADABgYEAA7";

    [Fact]
    public async Task A_restore_previous_frame_does_not_cut_the_gif_short()
    {
        await EnsurePlatform();
        var dir = Directory.CreateTempSubdirectory("ccp-spiral-").FullName;
        var gif = Path.Combine(dir, "restore.gif");
        File.WriteAllBytes(gif, Convert.FromBase64String(RestorePreviousGif));
        var (frames, _) = SpiralOverlay.Decode(gif);
        try { Assert.Equal(3, frames.Count); }
        finally { foreach (var f in frames) f.Dispose(); Directory.Delete(dir, true); }
    }

    public static IEnumerable<object[]> DisposalPatterns() => new[]
    {
        new object[] { new[] { 1, 1, 1, 1, 1, 1, 1, 1 } },
        new object[] { new[] { 3, 3, 3, 3, 3, 3, 3, 3 } },
        new object[] { new[] { 1, 3, 3, 3, 3, 3, 3, 3 } },
        new object[] { new[] { 1, 2, 2, 2, 2, 2, 2, 2 } },
    };

    [Theory]
    [MemberData(nameof(DisposalPatterns))]
    public async Task All_disposal_patterns_keep_every_frame_and_restore_previous_accurately(int[] disposals)
    {
        await EnsurePlatform();
        const int size = 16;
        const int squareY = 6;
        int SquareX(int frame) => 2 * (frame - 1) % (size - 2);
        byte[] gif = BuildDisposalGif(disposals, size, squareY, SquareX);
        var dir = Directory.CreateTempSubdirectory("ccp-spiral-disposal-").FullName;
        var path = Path.Combine(dir, "disposal.gif");
        File.WriteAllBytes(path, gif);
        try
        {
            var (frames, _) = SpiralOverlay.Decode(path);
            try
            {
                Assert.Equal(disposals.Length, frames.Count);
                for (int f = 1; f < disposals.Length; f++)
                {
                    var px = ReadPixelBgra(frames[f], SquareX(f), squareY);
                    Assert.Equal((255, 255, 215, 0), (px[3], px[2], px[1], px[0])); // gold (R=255,G=215,B=0)
                    if (disposals.SequenceEqual(new[] { 1, 3, 3, 3, 3, 3, 3, 3 }) && f >= 2)
                    {
                        var prev = ReadPixelBgra(frames[f], SquareX(f - 1), squareY);
                        Assert.Equal((255, 40, 10, 60), (prev[3], prev[2], prev[1], prev[0])); // restored background
                    }
                    else if (disposals.SequenceEqual(new[] { 1, 1, 1, 1, 1, 1, 1, 1 }) && f == disposals.Length - 1)
                    {
                        var trail = ReadPixelBgra(frames[f], SquareX(1), squareY);
                        Assert.Equal((255, 255, 215, 0), (trail[3], trail[2], trail[1], trail[0])); // kept trail
                    }
                }
            }
            finally { foreach (var f in frames) f.Dispose(); }
        }
        finally { Directory.Delete(dir, true); }
    }

    private static byte[] ReadPixelBgra(global::Avalonia.Media.Imaging.Bitmap bmp, int x, int y)
    {
        var px = new byte[4];
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(px, System.Runtime.InteropServices.GCHandleType.Pinned);
        try { bmp.CopyPixels(new PixelRect(x, y, 1, 1), handle.AddrOfPinnedObject(), px.Length, 4); }
        finally { handle.Free(); }
        return px;
    }

    private static byte[] BuildDisposalGif(int[] disposals, int size, int squareY, Func<int, int> squareX)
    {
        byte[] palette = { 40, 10, 60, 255, 105, 180, 255, 215, 0, 0, 0, 0 };
        var ms = new MemoryStream();
        void U16(int v) { ms.WriteByte((byte)v); ms.WriteByte((byte)(v >> 8)); }
        byte[] Lzw(byte[] indices)
        {
            var output = new List<byte>();
            int acc = 0, bits = 0;
            void Code(int c) { acc |= c << bits; bits += 3; while (bits >= 8) { output.Add((byte)acc); acc >>= 8; bits -= 8; } }
            for (int i = 0; i < indices.Length; i += 2)
            {
                Code(4);
                Code(indices[i]);
                if (i + 1 < indices.Length) Code(indices[i + 1]);
            }
            Code(5);
            if (bits > 0) output.Add((byte)acc);
            return output.ToArray();
        }
        ms.Write(System.Text.Encoding.ASCII.GetBytes("GIF89a"));
        U16(size); U16(size);
        ms.WriteByte(0xF1); ms.WriteByte(0); ms.WriteByte(0);
        ms.Write(palette);
        ms.Write(new byte[] { 0x21, 0xFF, 0x0B });
        ms.Write(System.Text.Encoding.ASCII.GetBytes("NETSCAPE2.0"));
        ms.Write(new byte[] { 0x03, 0x01, 0x00, 0x00, 0x00 });
        for (int f = 0; f < disposals.Length; f++)
        {
            int x = f == 0 ? 0 : squareX(f), y = f == 0 ? 0 : squareY;
            int w = f == 0 ? size : 2, h = f == 0 ? size : 2;
            ms.Write(new byte[] { 0x21, 0xF9, 0x04, (byte)(disposals[f] << 2), 10, 0, 0, 0 });
            ms.WriteByte(0x2C); U16(x); U16(y); U16(w); U16(h); ms.WriteByte(0); ms.WriteByte(2);
            var data = Lzw(System.Linq.Enumerable.Repeat((byte)(f == 0 ? 0 : 2), w * h).ToArray());
            for (int i = 0; i < data.Length; i += 255)
            {
                int n = Math.Min(255, data.Length - i);
                ms.WriteByte((byte)n);
                ms.Write(data, i, n);
            }
            ms.WriteByte(0);
        }
        ms.WriteByte(0x3B);
        return ms.ToArray();
    }

    /// <summary>A path picked while the first decode is in flight is decoded once that lands, not dropped.</summary>
    [Fact]
    public async Task A_path_change_mid_decode_shows_the_new_spiral()
        => await WithShell(async (shell, s, gif) =>
        {
            var other = Path.Combine(Path.GetDirectoryName(gif)!, "other.gif");
            File.WriteAllBytes(other, Convert.FromBase64String(RestorePreviousGif));   // 8x8, the first is 4x4
            shell.StartEngine();
            var first = SpiralOverlay.Decoding!;
            s.SpiralPath = other;
            SpiralOverlay.Refresh(shell);   // the card's SelectSpiral, while the 4x4 decode runs
            await first;
            if (SpiralOverlay.Decoding is { } next) await next;
            Assert.True(SpiralOverlay.IsShowing);
            Assert.Equal(new PixelSize(8, 8), ((global::Avalonia.Media.Imaging.Bitmap)SpiralOverlay.Shown[0].Spiral.Source!).PixelSize);
        });

    // WPF AchievementService.cs:203,246-274: enabled + running survives window replacement.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RebuildsPreserveContinuousMinutesButStopAndPanicReset(bool panic)
        => WithShell(async (shell, s, gif) =>
        {
            var property = typeof(global::ConditioningControlPanel.Avalonia.App).GetProperty("Achievements",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
            var oldEngine = property.GetValue(null);
            var oldClock = SpiralOverlay.QuestMinutes.Clock;
            var oldQuery = ScreenList.QueryOverride;
            var oldDual = s.DualMonitorEnabled;
            var now = TimeSpan.Zero;
            var engine = new AchievementEngine(new AchievementStore(Path.Combine(Path.GetDirectoryName(gif)!, "achievements.json")));
            try
            {
                property.SetValue(null, engine);
                SpiralOverlay.CloseAll();
                SpiralOverlay.QuestMinutes.Clock = () => now;
                var screen = ScreenList.Enumerate(shell)[0];
                ScreenList.QueryOverride = _ => new[] { screen, screen };
                s.DualMonitorEnabled = true;
                s.SpiralTargetMonitor = 0;
                shell.StartEngine();
                await Settle();
                Assert.True(SpiralOverlay.IsShowing && SpiralOverlay.QuestMinutes.TickRunning);
                engine.Progress.ContinuousSpiralMinutes = 19.5;
                var window = SpiralOverlay.Shown[0];
                s.SpiralTargetMonitor = 1;
                SpiralOverlay.Refresh(shell);
                Assert.NotSame(window, SpiralOverlay.Shown[0]);
                Assert.Equal(19.5, engine.Progress.ContinuousSpiralMinutes);

                var other = Path.Combine(Path.GetDirectoryName(gif)!, "replacement.gif");
                File.Copy(gif, other);
                s.SpiralPath = other;
                SpiralOverlay.Refresh(shell);
                Assert.True(SpiralOverlay.QuestMinutes.TickRunning); // decode is still part of the run
                await Settle();
                Assert.True(SpiralOverlay.IsShowing);
                Assert.Equal(19.5, engine.Progress.ContinuousSpiralMinutes);
                now += TimeSpan.FromSeconds(30);
                SpiralOverlay.QuestMinutes.Sample(true);
                Assert.True(engine.Progress.IsUnlocked("spiral_eyes"));

                if (panic) PanicSurfaces.StopAll("test", shell);
                else MainShellWindow.StopEngine();
                Assert.False(SpiralOverlay.QuestMinutes.TickRunning);
                Assert.Equal(0, engine.Progress.ContinuousSpiralMinutes);
            }
            finally
            {
                SpiralOverlay.CloseAll();
                SpiralOverlay.QuestMinutes.Clock = oldClock;
                ScreenList.QueryOverride = oldQuery;
                s.DualMonitorEnabled = oldDual;
                property.SetValue(null, oldEngine);
            }
        });

    /// <summary>WPF PauseSession -> App.Overlay.Stop(), ResumeSession -> Start(); StartSession starts it.</summary>
    [Fact]
    public async Task Session_start_shows_it_pause_hides_it_resume_brings_it_back()
        => await WithShell(async (shell, s, gif) =>
        {
            var runner = global::ConditioningControlPanel.Avalonia.App.Sessions = new SessionRunner(new SessionLogService());
            try
            {
                s.SkipPauseXpWarning = true;
                var session = new Session { Id = "spiral_test", Name = "Spiral Test", DurationMinutes = 1 };
                (session.Settings.SpiralEnabled, session.Settings.SpiralOpacity, session.Settings.SpiralOpacityEnd) = (true, 40, 40);
                shell.StartSession(session);
                await Settle();
                Assert.True(runner.IsRunning && SpiralOverlay.IsShowing && SpiralOverlay.IsAnimating, Why());
                var pause = shell.Named<Button>("BtnPauseSession")!;
                pause.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));   // Pause
                await Task.Yield();
                Assert.True(runner.IsPaused);
                Assert.False(SpiralOverlay.IsShowing || SpiralOverlay.IsAnimating);
                pause.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));   // Resume
                Assert.False(runner.IsPaused);
                Assert.True(SpiralOverlay.IsShowing && SpiralOverlay.IsAnimating);
            }
            finally
            {
                runner.Stop();
                CoreSession.IsSessionRunningProvider = null;
                global::ConditioningControlPanel.Avalonia.App.Sessions = null;
            }
        });

    [Fact]
    public async Task A_session_spiral_starts_at_its_minute_ramps_then_hands_the_slider_back()
        => await WithShell(async (shell, s, gif) =>
        {
            var runner = global::ConditioningControlPanel.Avalonia.App.Sessions = new SessionRunner(new SessionLogService());
            try
            {
                var session = new Session { Id = "spiral_ramp", Name = "Spiral Ramp", DurationMinutes = 20 };
                session.Settings.RampCurve = RampCurve.Linear;
                (session.Settings.SpiralEnabled, session.Settings.SpiralStartMinute) = (true, 5);
                (session.Settings.SpiralOpacity, session.Settings.SpiralOpacityEnd) = (10, 50);
                shell.StartSession(session);
                await Settle();
                var at = runner.SpiralStartMinute;
                Assert.InRange(at, 2.0, 8.0);   // SessionEngine.RandomizeStartTimes: +-3 min
                Assert.False(s.SpiralEnabled || SpiralOverlay.IsShowing, Why());   // delayed: off until its minute

                runner.Tick(TimeSpan.FromMinutes(at - 0.01));
                shell.OnSessionTick();
                Assert.False(SpiralOverlay.IsShowing);
                var refreshes = SpiralOverlay.Refreshes;
                runner.Tick(TimeSpan.FromMinutes(at - 0.005));
                shell.OnSessionTick();
                Assert.Equal(refreshes, SpiralOverlay.Refreshes);   // nothing moved: no per-tick screen/file probe
                runner.Tick(TimeSpan.FromMinutes((at + 20) / 2));   // halfway through the spiral's own window
                shell.OnSessionTick();
                await Settle();
                shell.OnSessionTick();
                Assert.True(SpiralOverlay.IsShowing, Why());
                Assert.Equal(30, runner.SpiralOpacity!.Value, 2);
                Assert.Equal(SpiralFrames.Paint(0.30), SpiralOverlay.Shown[0].Spiral.Opacity, 3);
                runner.Tick(TimeSpan.FromMinutes((at + 20) / 2 + 1));   // the ramp moved: repainted
                shell.OnSessionTick();
                Assert.Equal(SpiralFrames.Paint(runner.SpiralOpacity!.Value / 100), SpiralOverlay.Shown[0].Spiral.Opacity, 3);
                Assert.Equal(40, s.SpiralOpacity);   // the user's slider is held, never written (#897)
            }
            finally
            {
                runner.Stop();
                CoreSession.IsSessionRunningProvider = null;
                global::ConditioningControlPanel.Avalonia.App.Sessions = null;
            }
            Assert.Null(runner.SpiralOpacity);   // WPF ReleaseOpacityRampHolds
            Assert.Equal(SpiralFrames.Paint(0.40), SpiralOverlay.PaintedOpacity, 3);
        });

    /// <summary>Waits out every in-flight decode, including one a landing decode starts for a newer path.</summary>
    private static async Task Settle()
    {
        while (SpiralOverlay.Decoding is { IsCompleted: false } d) await d;
    }

    [Fact]
    public Task OwnerCloseStopsSpiralAndPanicKeepsItStopped()
        => WithShell(async (shell, s, gif) =>
        {
            var owner = new Window();
            owner.Show();
            try
            {
                CoreSession.IsEngineRunningProvider = () => true;
                SpiralOverlay.Refresh(owner);
                await Settle();
                Assert.True(SpiralOverlay.IsShowing, Why());
                owner.Close();
                Assert.False(SpiralOverlay.IsShowing || SpiralOverlay.IsAnimating || SpiralOverlay.IsReconciling);
                PanicSurfaces.StopAll("test", shell);
                await Settle();
                Assert.False(SpiralOverlay.IsShowing || SpiralOverlay.IsAnimating || SpiralOverlay.IsReconciling);
            }
            finally { owner.Close(); }
        });

    private static string Why()
    {
        var sessions = global::ConditioningControlPanel.Avalonia.App.Sessions;
        return $"windows={SpiralOverlay.Shown.Count} decoding={SpiralOverlay.Decoding?.Status} engine={CoreEngine.IsRunning} " +
        $"sessions={sessions?.IsRunning}/{sessions?.IsPaused} " +
        $"enabled={CoreSettings.Current.SpiralEnabled} path={CoreSettings.Current.SpiralPath} exists={File.Exists(CoreSettings.Current.SpiralPath)}";
    }

    private static async Task WithShell(Func<MainShellWindow, AppSettings, string, Task> body)
    {
        var dir = Directory.CreateTempSubdirectory("ccp-spiral-").FullName;
        var gif = Path.Combine(dir, "tiny.gif");
        File.WriteAllBytes(gif, Convert.FromBase64String(TinyGif));
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var s = CoreSettings.Current;
            var saved = (s.SpiralEnabled, s.SpiralPath, s.SpiralOpacity, s.SpiralTargetMonitor, s.SkipPauseXpWarning);
            var provider = CoreSession.IsEngineRunningProvider;
            var shell = new MainShellWindow();
            shell.Show();
            try
            {
                CoreSession.IsEngineRunningProvider = () => CoreEngine.IsRunning;
                CoreEngine.StoppedHook = shell.OnEngineStopped;
                SpiralOverlay.SkipPlatformChecksForTests = true;
                await Settle();   // P02: an earlier test's decode still in flight would swallow this test's first one
                (s.SpiralEnabled, s.SpiralPath, s.SpiralOpacity, s.SpiralTargetMonitor) = (true, gif, 40, -1);
                await body(shell, s, gif);
            }
            finally
            {
                CoreEngine.StoppedHook = null;
                CoreEngine.Stop();
                SpiralOverlay.CloseAll();
                SpiralOverlay.SkipPlatformChecksForTests = false;
                CoreSession.IsEngineRunningProvider = provider;
                (s.SpiralEnabled, s.SpiralPath, s.SpiralOpacity, s.SpiralTargetMonitor, s.SkipPauseXpWarning) = saved;
                shell.Close();
                Directory.Delete(dir, true);
            }
        });
    }

    [Fact]
    public void Spiral_settings_round_trip_through_settings_json()
    {
        var a = new AppSettings { SpiralEnabled = true, SpiralOpacity = 73, SpiralTargetMonitor = 1, SpiralPath = "/x/s.gif", SpiralRandomize = true };
        var b = JsonConvert.DeserializeObject<AppSettings>(JsonConvert.SerializeObject(a))!;
        Assert.Equal((true, 73, 1, "/x/s.gif", true), (b.SpiralEnabled, b.SpiralOpacity, b.SpiralTargetMonitor, b.SpiralPath, b.SpiralRandomize));
    }
}
