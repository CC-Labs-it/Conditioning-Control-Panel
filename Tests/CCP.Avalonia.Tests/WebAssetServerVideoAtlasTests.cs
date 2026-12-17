using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using OpenCvSharp;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

public class WebAssetServerVideoAtlasTests(ITestOutputHelper output)
{
    static HttpClient Client() =>
        new(new HttpClientHandler { UseCookies = true, CookieContainer = new CookieContainer() });

    static string WriteSyntheticMp4(string path, int width, int height, double fps, int frameCount, Func<int, Scalar> colorAt)
    {
        using var writer = new VideoWriter(path, VideoWriter.FourCC('m', 'p', '4', 'v'), fps, new Size(width, height));
        Assert.True(writer.IsOpened(), $"Failed to open VideoWriter for {path}");
        using var frame = new Mat(height, width, MatType.CV_8UC3);
        for (int i = 0; i < frameCount; i++)
        {
            frame.SetTo(colorAt(i));
            writer.Write(frame);
        }
        writer.Release();
        return path;
    }

    static (double StripMean, double TopMean) SampleCellStripAndTop(SKBitmap bmp, int cellX, int cellY, int cellW, int cellH)
    {
        int stripH = Math.Clamp((int)MathF.Round(cellH * 0.12f), 8, 44);
        double stripSum = 0;
        int stripCount = 0;
        for (int y = cellY + cellH - stripH + 1; y < cellY + cellH - 1; y++)
        {
            for (int x = cellX + 2; x < cellX + cellW - 2; x += 2)
            {
                var px = bmp.GetPixel(x, y);
                stripSum += 0.2126 * px.Red + 0.7152 * px.Green + 0.0722 * px.Blue;
                stripCount++;
            }
        }

        double topSum = 0;
        int topCount = 0;
        for (int y = cellY + 2; y < cellY + Math.Max(4, cellH / 3); y += 2)
        {
            for (int x = cellX + 2; x < cellX + cellW - 2; x += 2)
            {
                var px = bmp.GetPixel(x, y);
                topSum += 0.2126 * px.Red + 0.7152 * px.Green + 0.0722 * px.Blue;
                topCount++;
            }
        }
        return (stripSum / Math.Max(1, stripCount), topSum / Math.Max(1, topCount));
    }

    [Fact]
    public async Task MultiFrameVideo_ProducesAnimated4x4WebpSheetWithDistinctCells()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-vid-atlas-multi-").FullName;
        try
        {
            var web = Directory.CreateDirectory(Path.Combine(dir, "web")).FullName;
            var assets = Directory.CreateDirectory(Path.Combine(dir, "assets")).FullName;
            // BGR colors for 4 distinct frames: Red, Green, Blue, Yellow
            var colors = new[]
            {
                new Scalar(20, 20, 235),
                new Scalar(20, 235, 20),
                new Scalar(235, 20, 20),
                new Scalar(20, 235, 235),
            };
            var clipPath = WriteSyntheticMp4(Path.Combine(assets, "anim.mp4"), 128, 96, fps: 10.0, frameCount: 4, i => colors[i]);

            using var server = new WebAssetServer(web) { AssetsRoot = () => assets, DisabledAssets = () => null };
            using var http = Client();
            var ct = TestContext.Current.CancellationToken;
            var res = await http.GetAsync(server.MediaAtlasAssetUrl("anim.mp4", 256) + "&ccp_t=" + server.Token, ct);

            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.Equal("image/webp", res.Content.Headers.ContentType?.MediaType);
            Assert.Equal("4", Assert.Single(res.Headers.GetValues("X-Atlas-Frames")));
            Assert.Equal("4", Assert.Single(res.Headers.GetValues("X-Atlas-Cols")));
            double fps = double.Parse(Assert.Single(res.Headers.GetValues("X-Atlas-Fps")), CultureInfo.InvariantCulture);
            Assert.InRange(fps, 0.5, 18.0);
            Assert.Equal("256", Assert.Single(res.Headers.GetValues("X-Atlas-TilePx")));

            var bytes = await res.Content.ReadAsByteArrayAsync(ct);
            Assert.NotEmpty(bytes);
            using var sheet = SKBitmap.Decode(bytes);
            Assert.NotNull(sheet);
            Assert.Equal(256, sheet!.Width);
            Assert.Equal(256, sheet.Height);

            // Cell centers on row 0 (cellPx = 64): Red, Green, Blue, Yellow
            var c0 = sheet.GetPixel(32, 32);
            var c1 = sheet.GetPixel(96, 32);
            var c2 = sheet.GetPixel(160, 32);
            var c3 = sheet.GetPixel(224, 32);
            Assert.True(c0.Red > 170 && c0.Green < 70 && c0.Blue < 70, $"Cell 0 expected red, got {c0}");
            Assert.True(c1.Green > 170 && c1.Red < 70 && c1.Blue < 70, $"Cell 1 expected green, got {c1}");
            Assert.True(c2.Blue > 170 && c2.Red < 70 && c2.Green < 70, $"Cell 2 expected blue, got {c2}");
            Assert.True(c3.Red > 170 && c3.Green > 170 && c3.Blue < 70, $"Cell 3 expected yellow, got {c3}");

            // Unused cell 4 (row 1, col 0) keeps cabinet background #15121B
            var unused = sheet.GetPixel(32, 96);
            Assert.InRange(unused.Red, 16, 28);
            Assert.InRange(unused.Green, 13, 25);
            Assert.InRange(unused.Blue, 22, 34);

            // Direct decode timing check
            var sw = Stopwatch.StartNew();
            var direct = WebAssetServer.DecodeVideoAtlas(clipPath, 256, isScrolller: false, ct);
            sw.Stop();
            Assert.NotNull(direct);
            output.WriteLine($"4-frame 128x96 -> 256px WebP: {sw.Elapsed.TotalMilliseconds:F1} ms, {direct!.Bytes.Length / 1024.0:F2} KB");
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void SingleFrameVideo_FallsBackCleanlyToFullTilePoster()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-vid-atlas-one-").FullName;
        try
        {
            // Single bright cyan frame (BGR: 235, 235, 20)
            var clipPath = WriteSyntheticMp4(Path.Combine(dir, "single.mp4"), 128, 96, fps: 24.0, frameCount: 1, _ => new Scalar(235, 235, 20));

            var sw = Stopwatch.StartNew();
            var entry = WebAssetServer.DecodeVideoAtlas(clipPath, 256, isScrolller: false, TestContext.Current.CancellationToken);
            sw.Stop();

            Assert.NotNull(entry);
            Assert.Equal("image/webp", entry!.ContentType);
            Assert.Equal(1, entry.Frames);
            Assert.Equal(1, entry.Cols);
            Assert.Equal(0.0, entry.Fps);
            Assert.Equal(256, entry.TilePx);

            using var bmp = SKBitmap.Decode(entry.Bytes);
            Assert.NotNull(bmp);
            Assert.Equal(256, bmp!.Width);
            Assert.Equal(256, bmp.Height);
            // Must fill the whole tile, not only the top-left 64x64 cell
            var bottomRight = bmp.GetPixel(220, 220);
            Assert.True(bottomRight.Blue > 170 && bottomRight.Green > 170 && bottomRight.Red < 70, $"Expected full-tile cyan at (220,220), got {bottomRight}");

            output.WriteLine($"1-frame 128x96 -> 256px WebP: {sw.Elapsed.TotalMilliseconds:F1} ms, {entry.Bytes.Length / 1024.0:F2} KB");
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ScrolllerMultiFrameVideo_BakesCreditStripOntoEverySampledCell()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-vid-atlas-scrolller-").FullName;
        try
        {
            var clipPath = WriteSyntheticMp4(Path.Combine(dir, "bright.mp4"), 128, 128, fps: 12.0, frameCount: 6, _ => new Scalar(245, 245, 245));
            var ct = TestContext.Current.CancellationToken;

            var local = WebAssetServer.DecodeVideoAtlas(clipPath, 256, isScrolller: false, ct);
            var scrolller = WebAssetServer.DecodeVideoAtlas(clipPath, 256, isScrolller: true, ct);
            Assert.NotNull(local);
            Assert.NotNull(scrolller);
            Assert.Equal(6, scrolller!.Frames);
            Assert.Equal(4, scrolller.Cols);
            Assert.InRange(scrolller.Fps, 0.5, 18.0);

            using var localBmp = SKBitmap.Decode(local!.Bytes);
            using var scrolllerBmp = SKBitmap.Decode(scrolller.Bytes);
            Assert.NotNull(localBmp);
            Assert.NotNull(scrolllerBmp);

            for (int slot = 0; slot < scrolller.Frames; slot++)
            {
                int col = slot % 4;
                int row = slot / 4;
                var (localStrip, localTop) = SampleCellStripAndTop(localBmp!, col * 64, row * 64, 64, 64);
                var (scStrip, scTop) = SampleCellStripAndTop(scrolllerBmp!, col * 64, row * 64, 64, 64);
                Assert.True(localTop > 200 && localStrip > 200, $"Local cell {slot} must stay bright without strip (top={localTop:F1}, strip={localStrip:F1})");
                Assert.True(scTop > 200, $"Scrolller cell {slot} top must stay bright (top={scTop:F1})");
                Assert.True(scStrip < 140, $"Scrolller cell {slot} bottom must carry dark credit strip (strip={scStrip:F1})");
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void LongVideo_CapsWindowAtSixSecondsAndSkipsDarkLeadInAndHonorsCancellation()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-vid-atlas-long-").FullName;
        try
        {
            // 300 frames at 30 fps = 10 seconds; first 5 frames black, remaining frames bright green-to-blue gradient
            var clipPath = WriteSyntheticMp4(Path.Combine(dir, "long.mp4"), 160, 120, fps: 30.0, frameCount: 300, i =>
            {
                if (i < 5) return new Scalar(0, 0, 0);
                int g = Math.Max(40, 240 - (i * 200 / 300));
                int b = Math.Min(240, 40 + (i * 200 / 300));
                return new Scalar(b, g, 30);
            });

            var ct = TestContext.Current.CancellationToken;
            var sw256 = Stopwatch.StartNew();
            var entry256 = WebAssetServer.DecodeVideoAtlas(clipPath, 256, isScrolller: false, ct);
            sw256.Stop();

            var sw512 = Stopwatch.StartNew();
            var entry512 = WebAssetServer.DecodeVideoAtlas(clipPath, 512, isScrolller: true, ct);
            sw512.Stop();

            Assert.NotNull(entry256);
            Assert.Equal("image/webp", entry256!.ContentType);
            Assert.Equal(16, entry256.Frames);
            Assert.Equal(4, entry256.Cols);
            // 16 frames across capped 6s window -> ~2.667 fps (would be 1.6 fps if uncapped across 10s)
            Assert.InRange(entry256.Fps, 2.2, 3.2);
            Assert.True(sw256.ElapsedMilliseconds < 2500, $"Long video decode exceeded budget: {sw256.ElapsedMilliseconds} ms");

            Assert.NotNull(entry512);
            Assert.Equal(16, entry512!.Frames);
            Assert.Equal(4, entry512.Cols);

            // Dark lead-in frame 0 was skipped, so cell 0 must be bright (not black)
            using var bmp = SKBitmap.Decode(entry256.Bytes);
            Assert.NotNull(bmp);
            var cell0 = bmp!.GetPixel(32, 32);
            Assert.True((cell0.Red + cell0.Green + cell0.Blue) / 3.0 > 60.0, $"Expected bright cell 0 after dark lead-in skip, got {cell0}");

            // Pre-cancelled token throws OperationCanceledException
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Assert.Throws<OperationCanceledException>(() =>
                WebAssetServer.DecodeVideoAtlas(clipPath, 256, isScrolller: false, cancelled.Token));

            output.WriteLine($"300-frame 160x120 -> 256px WebP: {sw256.Elapsed.TotalMilliseconds:F1} ms, {entry256.Bytes.Length / 1024.0:F2} KB (fps={entry256.Fps})");
            output.WriteLine($"300-frame 160x120 -> 512px WebP (scrolller): {sw512.Elapsed.TotalMilliseconds:F1} ms, {entry512.Bytes.Length / 1024.0:F2} KB (fps={entry512.Fps})");
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ShippedMp4Assets_DecodeWithinLatencyAndSizeBudget()
    {
        var ct = TestContext.Current.CancellationToken;
        var clips = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "Assets", "bubblecount-2s.mp4"),
            Path.Combine(AppContext.BaseDirectory, "Assets", "voice-video-30s.mp4"),
        };

        foreach (var clip in clips)
        {
            foreach (int tilePx in new[] { 256, 512 })
            {
                // Warm up once, then measure steady-state decode
                var warm = WebAssetServer.DecodeVideoAtlas(clip, tilePx, isScrolller: true, ct);
                Assert.NotNull(warm);

                var sw = Stopwatch.StartNew();
                var entry = WebAssetServer.DecodeVideoAtlas(clip, tilePx, isScrolller: true, ct);
                sw.Stop();

                Assert.NotNull(entry);
                Assert.Equal("image/webp", entry!.ContentType);
                Assert.InRange(entry.Frames, 2, 16);
                Assert.Equal(4, entry.Cols);
                Assert.InRange(entry.Fps, 0.5, 18.0);
                Assert.True(sw.ElapsedMilliseconds < 1500, $"{Path.GetFileName(clip)} ({tilePx}px) took {sw.ElapsedMilliseconds} ms");

                output.WriteLine($"{Path.GetFileName(clip)} ({tilePx}px, scrolller): {sw.Elapsed.TotalMilliseconds:F1} ms, {entry.Bytes.Length / 1024.0:F2} KB, frames={entry.Frames}, cols={entry.Cols}, fps={entry.Fps}");
            }
        }
    }
}
