using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Platform;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Models;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>An animated flash decodes under WPF's flash rules (Core FlashFrames), not the spiral's:
/// a 2048 px cap rather than 1280, ComputeDecodeMaxDim tier/ImageScale sizing, the 4096x4096 source guard,
/// at least 10 frames kept, 600 decoded, the kept frames' average delay, and the shared 2-permit off-thread
/// decode gate (WPF AnimatedWebp.cs:71,89,175,182-188,242-244, FlashService.cs:1489-1500).</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class FlashDecodeBudgetTests
{
    [Fact]
    public void A_big_clip_decodes_at_2048_and_keeps_ten_frames() => AvaloniaTestDispatcher.Run(() =>
    {
        Setup();
        // 3000x1000 at 2048 px: 5.3 MiB a frame, so 30 MB would hold 5 of 12; WPF keeps 10 (stride 2).
        var path = WriteGif(3000, 1000, 12, _ => 5, out var dir);
        var (frames, delay) = SpiralOverlay.Decode(path, 4000, flash: true);
        try
        {
            Assert.Equal(new PixelSize(2048, 683), frames[0].PixelSize);
            Assert.Equal(6, frames.Count);
            Assert.Equal(TimeSpan.FromMilliseconds(100), delay);
        }
        finally { foreach (var f in frames) f.Dispose(); Directory.Delete(dir, true); }
    });

    [Fact]
    public void A_long_clip_stops_at_600_and_plays_the_kept_frames_average_delay() => AvaloniaTestDispatcher.Run(() =>
    {
        Setup();
        // 700 frames: stride 12 over all 700, but only 0..588 are decoded -> 50 kept.
        // The kept frames alternate 20 and 80 ms: average 50 x 12 = 600 ms (the spiral rule says 20 x 12).
        var path = WriteGif(1, 1, 700, i => i % 24 == 0 ? 2 : 8, out var dir);
        var (frames, delay) = SpiralOverlay.Decode(path, 100, flash: true);
        try
        {
            Assert.Equal(50, frames.Count);
            Assert.Equal(TimeSpan.FromMilliseconds(600), delay);
        }
        finally { foreach (var f in frames) f.Dispose(); Directory.Delete(dir, true); }
    });

    [Fact]
    public void An_animated_flash_above_4096x4096_is_rejected_before_frame_decode() => AvaloniaTestDispatcher.Run(() =>
    {
        Setup();
        // WPF AnimatedWebp.cs:175: 4097x4096 = 16,781,312 px > 4096^2 is refused before allocating the canvas.
        var path = WriteGif(4097, 4096, 2, _ => 5, out var dir);
        var (frames, _) = SpiralOverlay.Decode(path, 2048, flash: true);
        try { Assert.Empty(frames); }
        finally { foreach (var f in frames) f.Dispose(); Directory.Delete(dir, true); }
    });

    [Fact]
    public Task LoadPictures_caps_animated_and_still_decodes_to_ComputeDecodeMaxDim_for_tier_and_scale() =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            Setup();
            var s = CoreSettings.Current;
            var saved = (s.PerformanceMode, s.AutoPerformanceMode, s.ImageScale, s.MediaSource, s.LighterEffects);
            var oldRoot = CorePaths.EffectiveAssetsProvider;
            var gifRoot = Directory.CreateTempSubdirectory("ccp-flash-dim-gif-").FullName;
            var pngRoot = Directory.CreateTempSubdirectory("ccp-flash-dim-png-").FullName;
            try
            {
                var gifPath = WriteGif(3000, 2000, 4, _ => 5, out var gifTmp);
                var gifImages = Directory.CreateDirectory(Path.Combine(gifRoot, "images")).FullName;
                File.Move(gifPath, Path.Combine(gifImages, "wide.gif"));
                Directory.Delete(gifTmp, true);

                var pngImages = Directory.CreateDirectory(Path.Combine(pngRoot, "images")).FullName;
                WritePng(Path.Combine(pngImages, "tall.png"), 2000, 3000);

                var screen = MultiMonitorResultTests.MakeScreen(1.0, new PixelRect(0, 0, 3840, 2160), new PixelRect(0, 0, 3840, 2160), true);
                s.MediaSource = "local";
                s.AutoPerformanceMode = false;
                s.LighterEffects = LighterEffectsMode.Off;

                // Performance tier + 100% scale -> 512 px cap (4K placement rect is 1296x864 / 576x864).
                s.PerformanceMode = true;
                s.ImageScale = 100;
                CorePaths.EffectiveAssetsProvider = () => gifRoot;
                var perfGif = await FlashOverlay.LoadPicturesAsync(1, new[] { screen }, new[] { 0 }, s, new List<PixelRect>(), null);
                try
                {
                    var pic = Assert.Single(perfGif);
                    Assert.Equal(512, Math.Max(pic.Bitmap.PixelSize.Width, pic.Bitmap.PixelSize.Height));
                }
                finally { foreach (var p in perfGif) p.Bitmap.Dispose(); }

                CorePaths.EffectiveAssetsProvider = () => pngRoot;
                var perfPng = await FlashOverlay.LoadPicturesAsync(1, new[] { screen }, new[] { 0 }, s, new List<PixelRect>(), null);
                try
                {
                    var pic = Assert.Single(perfPng);
                    Assert.Equal(512, Math.Max(pic.Bitmap.PixelSize.Width, pic.Bitmap.PixelSize.Height));
                }
                finally { foreach (var p in perfPng) p.Bitmap.Dispose(); }

                // Quality tier + 100% scale -> 1024 px cap (still below 1296 display long side).
                s.PerformanceMode = false;
                s.ImageScale = 100;
                CorePaths.EffectiveAssetsProvider = () => gifRoot;
                var quality100 = await FlashOverlay.LoadPicturesAsync(1, new[] { screen }, new[] { 0 }, s, new List<PixelRect>(), null);
                try
                {
                    var pic = Assert.Single(quality100);
                    Assert.Equal(1024, Math.Max(pic.Bitmap.PixelSize.Width, pic.Bitmap.PixelSize.Height));
                }
                finally { foreach (var p in quality100) p.Bitmap.Dispose(); }

                // Quality tier + 150% scale -> 1536 px cap (below 1944 display long side).
                s.ImageScale = 150;
                var quality150 = await FlashOverlay.LoadPicturesAsync(1, new[] { screen }, new[] { 0 }, s, new List<PixelRect>(), null);
                try
                {
                    var pic = Assert.Single(quality150);
                    Assert.Equal(1536, Math.Max(pic.Bitmap.PixelSize.Width, pic.Bitmap.PixelSize.Height));
                }
                finally { foreach (var p in quality150) p.Bitmap.Dispose(); }
            }
            finally
            {
                FlashOverlay.CloseAll(final: false);
                CorePaths.EffectiveAssetsProvider = oldRoot;
                (s.PerformanceMode, s.AutoPerformanceMode, s.ImageScale, s.MediaSource, s.LighterEffects) = saved;
                Directory.Delete(gifRoot, true);
                Directory.Delete(pngRoot, true);
            }
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Burst_decode_runs_off_ui_thread_waits_on_two_permit_gate_and_cancels_cleanly_on_CloseAll(bool animated) =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            Setup();
            var s = CoreSettings.Current;
            var saved = (s.MediaSource, s.PerformanceMode, s.AutoPerformanceMode, s.ImageScale);
            var oldRoot = CorePaths.EffectiveAssetsProvider;
            var root = Directory.CreateTempSubdirectory("ccp-flash-gate-").FullName;
            using var entered = new CountdownEvent(2);
            using var release = new ManualResetEventSlim();
            Task Hold() => Task.Factory.StartNew(() => SpiralOverlay.RunGatedDecode(() =>
            {
                entered.Signal();
                release.Wait();
                return 0;
            }), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            var holder1 = Hold();
            var holder2 = Hold();
            try
            {
                var images = Directory.CreateDirectory(Path.Combine(root, "images")).FullName;
                if (animated)
                {
                    var gif = WriteGif(64, 64, 4, _ => 5, out var tmp);
                    File.Move(gif, Path.Combine(images, "clip.gif"));
                    Directory.Delete(tmp, true);
                }
                else
                {
                    WritePng(Path.Combine(images, "still.png"), 64, 64);
                }

                s.MediaSource = "local";
                s.PerformanceMode = false;
                s.AutoPerformanceMode = false;
                s.ImageScale = 100;
                CorePaths.EffectiveAssetsProvider = () => root;
                var screen = MultiMonitorResultTests.MakeScreen(1.0, new PixelRect(0, 0, 1920, 1080), new PixelRect(0, 0, 1920, 1080), true);

                Assert.True(entered.Wait(TimeSpan.FromSeconds(10)), "two holders must occupy the 2-permit gate");

                // An animated Deck prefetch reads metadata only, even when both decoders are busy.
                if (animated)
                {
                    var card = new FlashOverlayWindow { DeckRect = new PixelRect(0, 0, 400, 300) };
                    try
                    {
                        card.AttachDeck(ConditioningControlPanel.Services.Flash.FlickerDeck.Create(0, new Random(7)), 48, 1);
                        await FlashOverlay.PrefetchDeck(card, localOnly: true).WaitAsync(TimeSpan.FromSeconds(5));
                        Assert.Equal(Path.Combine(images, "clip.gif"), card.DeckReadyPath);
                        Assert.Null(card.DeckReady);
                    }
                    finally { card.Close(); }
                }

                var pending = FlashOverlay.LoadPicturesAsync(1, new[] { screen }, new[] { 0 }, s, new List<PixelRect>(), null);
                await Task.Delay(200);
                Assert.False(pending.IsCompleted, "flash decode must run off the UI thread and wait on the 2-permit gate");

                // Stop/panic while both permits are still held must cancel the queued decode promptly without leaking.
                FlashOverlay.CloseAll(final: false);
                var cancelled = await pending.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Empty(cancelled);

                // Releasing the permits allows a fresh burst decode to succeed cleanly.
                release.Set();
                await Task.WhenAll(holder1, holder2).WaitAsync(TimeSpan.FromSeconds(10));
                var fresh = await FlashOverlay.LoadPicturesAsync(1, new[] { screen }, new[] { 0 }, s, new List<PixelRect>(), null);
                try { Assert.Single(fresh); }
                finally { foreach (var p in fresh) p.Bitmap.Dispose(); }
            }
            finally
            {
                FlashOverlay.CloseAll(final: false);
                release.Set();
                await Task.WhenAll(holder1, holder2).WaitAsync(TimeSpan.FromSeconds(10));
                CorePaths.EffectiveAssetsProvider = oldRoot;
                (s.MediaSource, s.PerformanceMode, s.AutoPerformanceMode, s.ImageScale) = saved;
                Directory.Delete(root, true);
            }
        });

    private static void WritePng(string path, int width, int height)
    {
        using var bmp = new SKBitmap(width, height);
        bmp.Erase(new SKColor(220, 80, 160, 255));
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        using var fs = File.Create(path);
        data.SaveTo(fs);
    }

    [Fact]
    public void DecodeFailuresWarnOncePerPathAndThenLogDebug()
    {
        var method = typeof(FlashOverlay).GetMethod("LogDecodeFailure", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(method);
        var sink = new DecodeLogSink();
        var previous = Serilog.Log.Logger;
        using var logger = new Serilog.LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(sink).CreateLogger();
        Serilog.Log.Logger = logger;
        try
        {
            var path = Guid.NewGuid().ToString();
            method.Invoke(null, new object[] { path, "bad data" });
            method.Invoke(null, new object[] { path.ToUpperInvariant(), "bad data" });
            method.Invoke(null, new object[] { path + "other", "bad data" });
            Assert.Equal(new[] { Serilog.Events.LogEventLevel.Warning, Serilog.Events.LogEventLevel.Debug, Serilog.Events.LogEventLevel.Warning }, sink.Levels);
        }
        finally { Serilog.Log.Logger = previous; }
    }

    private sealed class DecodeLogSink : Serilog.Core.ILogEventSink
    {
        public List<Serilog.Events.LogEventLevel> Levels { get; } = new();
        public void Emit(Serilog.Events.LogEvent logEvent) => Levels.Add(logEvent.Level);
    }

    /// <summary>A looping GIF with a <paramref name="width"/> x <paramref name="height"/> screen and
    /// <paramref name="count"/> one-pixel frames, frame i lasting <paramref name="delayCs"/>(i) centiseconds.</summary>
    internal static string WriteGif(int width, int height, int count, Func<int, int> delayCs, out string dir)
    {
        var b = new List<byte>();
        b.AddRange("GIF89a"u8.ToArray());
        b.AddRange(new byte[] { (byte)width, (byte)(width >> 8), (byte)height, (byte)(height >> 8), 0x80, 0, 0 });
        b.AddRange(new byte[] { 255, 0, 0, 0, 255, 0 });   // two-colour global table
        b.AddRange(new byte[] { 0x21, 0xFF, 0x0B });
        b.AddRange("NETSCAPE2.0"u8.ToArray());
        b.AddRange(new byte[] { 3, 1, 0, 0, 0 });
        for (var i = 0; i < count; i++)
        {
            var d = delayCs(i);
            b.AddRange(new byte[] { 0x21, 0xF9, 4, 0, (byte)d, (byte)(d >> 8), 0, 0 });
            b.AddRange(new byte[] { 0x2C, 0, 0, 0, 0, 1, 0, 1, 0, 0 });
            b.AddRange(new byte[] { 2, 2, 0x44, 0x01, 0 });   // LZW: clear, pixel 0, end
        }
        b.Add(0x3B);
        dir = Directory.CreateTempSubdirectory("ccp-flash-decode-").FullName;
        var path = Path.Combine(dir, "clip.gif");
        File.WriteAllBytes(path, b.ToArray());
        return path;
    }

    private static void Setup()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }
}
