using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.Fyp.Online;
using ConditioningControlPanel.Tests;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Avalonia head guards for Scrolller licence compliance (3.2 + 3.4) and web-surface panic wiring:
///   (a) No persistent on-disk glassroad Scrolller cache; leftover folder cleanup protects user media.
///   (b) Scrolller-backed atlas and media endpoints send Cache-Control: no-store, no-cache, must-revalidate + Pragma: no-cache.
///   (c) "My files" stays local/empty and never silently falls back to Scrolller.
///   (d) "via Scrolller" attribution strip is baked onto Scrolller atlas tiles (stills, animated GIF cells, video posters)
///       and absent on local user tiles.
///   (e) Avalonia native Scrolller credit surfaces and panic-over-web-pages wiring stay intact.
/// </summary>
public sealed class ScrolllerLicenceGuardsTests
{
    private static HttpClient Client() =>
        new(new HttpClientHandler { UseCookies = false });

    private static byte[] MakeSolidPng(int width, int height, SKColor color)
    {
        using var bmp = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(bmp)) canvas.Clear(color);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static byte[] MakeTwoFrameBrightGif()
    {
        var ms = new MemoryStream();
        void W(params byte[] b) => ms.Write(b, 0, b.Length);
        void W16(ushort v) { ms.WriteByte((byte)(v & 0xFF)); ms.WriteByte((byte)(v >> 8)); }
        W(0x47, 0x49, 0x46, 0x38, 0x39, 0x61);
        W16(2); W16(2);
        W(0x80, 0x00, 0x00);
        W(240, 240, 240, 200, 250, 220);
        W(0x21, 0xFF, 0x0B);
        W(System.Text.Encoding.ASCII.GetBytes("NETSCAPE2.0"));
        W(0x03, 0x01, 0x00, 0x00, 0x00);
        for (int f = 0; f < 2; f++)
        {
            W(0x21, 0xF9, 0x04, 0x04);
            W16(10);
            W(0x00, 0x00);
            W(0x2C); W16(0); W16(0); W16(2); W16(2); W(0x00);
            W(0x02, 0x03, 0x04, 0x00, 0x05, 0x00);
        }
        W(0x3B);
        return ms.ToArray();
    }

    private static void AssertNonCacheableScrolllerHeaders(HttpResponseMessage response)
    {
        Assert.True(response.Headers.TryGetValues("Cache-Control", out var ccValues), "missing Cache-Control");
        var cc = string.Join(", ", ccValues);
        Assert.Contains("no-store", cc, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("no-cache", cc, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("must-revalidate", cc, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("max-age", cc, StringComparison.OrdinalIgnoreCase);
        Assert.True(response.Headers.TryGetValues("Pragma", out var pragmaValues), "missing Pragma: no-cache");
        Assert.Contains("no-cache", string.Join(", ", pragmaValues), StringComparison.OrdinalIgnoreCase);
    }

    private static (double StripMeanLuma, double StripMaxLuma, double TopMeanLuma) SampleStripAndTop(SKBitmap bmp, int cellX, int cellY, int cellW, int cellH)
    {
        int stripTop = cellY + cellH - Math.Max(8, (int)Math.Round(cellH * 0.12));
        double stripSum = 0, stripMax = 0;
        int stripCount = 0;
        for (int y = stripTop + 1; y < cellY + cellH - 1; y++)
        {
            for (int x = cellX + 2; x < cellX + cellW - 2; x++)
            {
                var p = bmp.GetPixel(x, y);
                double luma = 0.2126 * p.Red + 0.7152 * p.Green + 0.0722 * p.Blue;
                stripSum += luma;
                if (luma > stripMax) stripMax = luma;
                stripCount++;
            }
        }
        double topSum = 0;
        int topCount = 0;
        for (int y = cellY + 2; y < cellY + Math.Max(6, cellH / 3); y++)
        {
            for (int x = cellX + 2; x < cellX + cellW - 2; x++)
            {
                var p = bmp.GetPixel(x, y);
                topSum += 0.2126 * p.Red + 0.7152 * p.Green + 0.0722 * p.Blue;
                topCount++;
            }
        }
        return (stripCount > 0 ? stripSum / stripCount : 0, stripMax, topCount > 0 ? topSum / topCount : 0);
    }

    [Fact]
    public async Task ScrolllerAtlasAndMediaEndpoints_AreStrictlyNonCacheableAndRespectOffSwitch()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-scrolller-nocache-").FullName;
        var prevEnabled = ScrolllerPolicy.Enabled;
        var prevCap = ScrolllerPolicy.MaxClipShortSide;
        try
        {
            var web = Directory.CreateDirectory(Path.Combine(dir, "web")).FullName;
            var assets = Directory.CreateDirectory(Path.Combine(dir, "assets")).FullName;
            var temp = Directory.CreateDirectory(Path.Combine(assets, ".temp")).FullName;
            var folder = Directory.CreateDirectory(Path.Combine(dir, "picked")).FullName;
            var legacyScrolller = Directory.CreateDirectory(Path.Combine(dir, "legacy-scrolller")).FullName;
            var brightPng = MakeSolidPng(64, 64, new SKColor(235, 245, 250, 255));

            File.WriteAllBytes(Path.Combine(assets, "local.png"), brightPng);
            File.WriteAllBytes(Path.Combine(folder, "mine.png"), brightPng);
            File.WriteAllBytes(Path.Combine(temp, "ccp_temp_remote_still.png"), brightPng);
            File.WriteAllBytes(Path.Combine(legacyScrolller, "item.png"), brightPng);

            ScrolllerPolicy.Apply(enabled: true, prevCap);
            using var server = new WebAssetServer(web)
            {
                AssetsRoot = () => assets,
                DisabledAssets = () => null,
                ScrolllerCached = _ => Path.Combine(temp, "ccp_temp_remote_still.png"),
            };
            server.SetGlassroadFolder(folder);
            server.SetGlassroadScrolllerFolder(legacyScrolller);
            using var http = Client();

            var scrolllerUrls = new[]
            {
                server.RaceAtlasAssetUrl(".temp/ccp_temp_remote_still.png", 256) + $"&ccp_t={server.Token}",
                server.MediaAtlasAssetUrl(".temp/ccp_temp_remote_still.png", 256) + $"&ccp_t={server.Token}",
                server.RaceAtlasScrolllerUrl("item.png", 256) + $"&ccp_t={server.Token}",
                server.MediaAtlasScrolllerUrl("item.png", 256) + $"&ccp_t={server.Token}",
                server.GlassroadScrolllerUrl("item.png") + $"?ccp_t={server.Token}",
                server.AssetUrl(".temp/ccp_temp_remote_still.png") + $"?ccp_t={server.Token}",
                server.RelayUrl("https://images.scrolller.com/test/still.png")!,
            };

            foreach (var url in scrolllerUrls)
            {
                var res = await http.GetAsync(url);
                Assert.Equal(HttpStatusCode.OK, res.StatusCode);
                AssertNonCacheableScrolllerHeaders(res);
            }

            // Local user files remain unaffected and do not carry Scrolller credit.
            var localRes = await http.GetAsync(server.MediaAtlasAssetUrl("local.png", 256) + $"&ccp_t={server.Token}");
            Assert.Equal(HttpStatusCode.OK, localRes.StatusCode);
            Assert.False(localRes.Headers.Contains("X-Atlas-Credit"));

            // Turning ScrolllerPolicy off immediately refuses Scrolller atlas and file endpoints with 403.
            ScrolllerPolicy.Apply(enabled: false, prevCap);
            foreach (var blocked in new[]
            {
                server.RaceAtlasAssetUrl(".temp/ccp_temp_remote_still.png", 256) + $"&ccp_t={server.Token}",
                server.MediaAtlasAssetUrl(".temp/ccp_temp_remote_still.png", 256) + $"&ccp_t={server.Token}",
                server.RaceAtlasScrolllerUrl("item.png", 256) + $"&ccp_t={server.Token}",
                server.GlassroadScrolllerUrl("item.png") + $"?ccp_t={server.Token}",
                server.AssetUrl(".temp/ccp_temp_remote_still.png") + $"?ccp_t={server.Token}",
            })
            {
                var res = await http.GetAsync(blocked);
                Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
                AssertNonCacheableScrolllerHeaders(res);
            }
        }
        finally
        {
            ScrolllerPolicy.Apply(prevEnabled, prevCap);
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task ScrolllerAtlasTiles_BakeViaScrolllerStripOnStillsGifsAndVideos_AndNeverOnLocalTiles()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-scrolller-strip-").FullName;
        var prevEnabled = ScrolllerPolicy.Enabled;
        var prevCap = ScrolllerPolicy.MaxClipShortSide;
        try
        {
            var web = Directory.CreateDirectory(Path.Combine(dir, "web")).FullName;
            var assets = Directory.CreateDirectory(Path.Combine(dir, "assets")).FullName;
            var temp = Directory.CreateDirectory(Path.Combine(assets, ".temp")).FullName;
            var folder = Directory.CreateDirectory(Path.Combine(dir, "picked")).FullName;

            var brightWhite = MakeSolidPng(64, 64, new SKColor(240, 240, 240, 255));
            var brightGif = MakeTwoFrameBrightGif();
            var sampleVideo = Path.Combine(AppContext.BaseDirectory, "Assets", "bubblecount-2s.mp4");

            File.WriteAllBytes(Path.Combine(assets, "local.png"), brightWhite);
            File.WriteAllBytes(Path.Combine(folder, "folder.png"), brightWhite);
            File.WriteAllBytes(Path.Combine(temp, "ccp_temp_remote_still.png"), brightWhite);
            File.WriteAllBytes(Path.Combine(temp, "ccp_temp_remote_anim.gif"), brightGif);
            File.Copy(sampleVideo, Path.Combine(temp, "ccp_temp_remote_clip.mp4"));

            ScrolllerPolicy.Apply(enabled: true, prevCap);
            using var server = new WebAssetServer(web) { AssetsRoot = () => assets, DisabledAssets = () => null };
            server.SetGlassroadFolder(folder);
            using var http = Client();

            // 1. Local asset and picked folder tiles stay pure bright white down to the bottom edge (no strip).
            foreach (var localUrl in new[]
            {
                server.MediaAtlasAssetUrl("local.png", 256) + $"&ccp_t={server.Token}",
                server.RaceAtlasFolderUrl("folder.png", 256) + $"&ccp_t={server.Token}",
            })
            {
                var res = await http.GetAsync(localUrl);
                Assert.Equal(HttpStatusCode.OK, res.StatusCode);
                Assert.False(res.Headers.Contains("X-Atlas-Credit"));
                using var bmp = SKBitmap.Decode(await res.Content.ReadAsByteArrayAsync());
                Assert.NotNull(bmp);
                var (stripMean, _, topMean) = SampleStripAndTop(bmp!, 0, 0, 256, 256);
                Assert.True(topMean > 220, $"local top should stay bright, got {topMean:F1}");
                Assert.True(stripMean > 220, $"local bottom must have NO Scrolller strip, got {stripMean:F1}");
            }

            // 2. Scrolller still tile on both /ccp.race-atlas/ and /ccp.media-atlas/ bakes the dark strip + white "via Scrolller" glyphs.
            foreach (var scrolllerUrl in new[]
            {
                server.RaceAtlasAssetUrl(".temp/ccp_temp_remote_still.png", 256) + $"&ccp_t={server.Token}",
                server.MediaAtlasAssetUrl(".temp/ccp_temp_remote_still.png", 256) + $"&ccp_t={server.Token}",
            })
            {
                var res = await http.GetAsync(scrolllerUrl);
                Assert.Equal(HttpStatusCode.OK, res.StatusCode);
                AssertNonCacheableScrolllerHeaders(res);
                Assert.Equal(ScrolllerCreditRules.Mark, Assert.Single(res.Headers.GetValues("X-Atlas-Credit")));

                using var bmp = SKBitmap.Decode(await res.Content.ReadAsByteArrayAsync());
                Assert.NotNull(bmp);
                var (stripMean, stripMax, topMean) = SampleStripAndTop(bmp!, 0, 0, 256, 256);
                Assert.True(topMean > 220, $"Scrolller still top should stay bright, got {topMean:F1}");
                Assert.True(stripMean < 130, $"Scrolller still bottom must carry dark attribution strip, got {stripMean:F1}");
                Assert.True(stripMax > 170, $"Scrolller still bottom strip must contain readable bright text pixels, got max {stripMax:F1}");
            }

            // 3. Scrolller animated GIF bakes the dark strip into EVERY sampled frame cell.
            var gifRes = await http.GetAsync(server.MediaAtlasAssetUrl(".temp/ccp_temp_remote_anim.gif", 256) + $"&ccp_t={server.Token}");
            Assert.Equal(HttpStatusCode.OK, gifRes.StatusCode);
            AssertNonCacheableScrolllerHeaders(gifRes);
            Assert.Equal(ScrolllerCreditRules.Mark, Assert.Single(gifRes.Headers.GetValues("X-Atlas-Credit")));
            using (var gifBmp = SKBitmap.Decode(await gifRes.Content.ReadAsByteArrayAsync()))
            {
                Assert.NotNull(gifBmp);
                // 2 sampled frames in a 4x4 grid -> cells (0,0) and (64,0), each 64x64.
                for (int col = 0; col < 2; col++)
                {
                    var (stripMean, _, topMean) = SampleStripAndTop(gifBmp!, col * 64, 0, 64, 64);
                    Assert.True(topMean > 180, $"GIF cell {col} top should stay bright, got {topMean:F1}");
                    Assert.True(stripMean < 140, $"GIF cell {col} bottom must carry Scrolller strip, got {stripMean:F1}");
                }
            }

            // 4. Scrolller video poster also carries X-Atlas-Credit and non-cacheable headers.
            var vidRes = await http.GetAsync(server.RaceAtlasAssetUrl(".temp/ccp_temp_remote_clip.mp4", 256) + $"&ccp_t={server.Token}");
            Assert.Equal(HttpStatusCode.OK, vidRes.StatusCode);
            AssertNonCacheableScrolllerHeaders(vidRes);
            Assert.Equal(ScrolllerCreditRules.Mark, Assert.Single(vidRes.Headers.GetValues("X-Atlas-Credit")));
            using (var vidBmp = SKBitmap.Decode(await vidRes.Content.ReadAsByteArrayAsync()))
            {
                Assert.NotNull(vidBmp);
                Assert.Equal(256, vidBmp!.Width);
            }
        }
        finally
        {
            ScrolllerPolicy.Apply(prevEnabled, prevCap);
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void GlassroadScrolllerCacheCleanup_RefusesProtectedFoldersAndSymlinks()
    {
        var prevOverride = GameWindow.GlassroadScrolllerCacheDirOverride;
        var temp = Directory.CreateTempSubdirectory("ccp-scrolller-sym-");
        var protectedDir = Directory.CreateTempSubdirectory("ccp-user-media-protected-");
        try
        {
            var userFile = Path.Combine(protectedDir.FullName, "keep.png");
            File.WriteAllBytes(userFile, new byte[] { 1, 2, 3 });

            Assert.True(GameWindow.IsProtectedUserFolder(CorePaths.UserData));
            Assert.True(GameWindow.IsProtectedUserFolder(CorePaths.EffectiveAssets));

            if (OperatingSystem.IsLinux())
            {
                var linkPath = Path.Combine(temp.FullName, "fake-cache-link");
                try
                {
                    Directory.CreateSymbolicLink(linkPath, protectedDir.FullName);
                    Assert.True(GameWindow.IsProtectedUserFolder(linkPath));
                    GameWindow.GlassroadScrolllerCacheDirOverride = () => linkPath;
                    Assert.Equal(0, GameWindow.PurgeAllGlassroadScrolllerCache());
                    Assert.True(File.Exists(userFile));
                }
                catch { }
            }
        }
        finally
        {
            GameWindow.GlassroadScrolllerCacheDirOverride = prevOverride;
            try { temp.Delete(true); } catch { }
            try { protectedDir.Delete(true); } catch { }
        }
    }

    [Fact]
    public void AvaloniaScrolllerCreditSurfaces_KeepBrandMarkAndNonInteractiveBadge()
    {
        var creditSrc = ReadAvalonia("Controls", "ScrolllerCredit.cs");
        Assert.Contains("IsHitTestVisible = false;", creditSrc);
        Assert.Contains("Text = ScrolllerCreditRules.Mark", creditSrc);
        Assert.Contains("GentleVisuals.FadeMs(", creditSrc);
        Assert.Contains("Text = \"Media from Scrolller\"", creditSrc);
        Assert.Contains("OpenHome()", creditSrc);
        Assert.Contains("label_online_media_credit", creditSrc);

        foreach (var rel in new[]
        {
            new[] { "Views", "Chaos", "ChaosGifCascadeOverlay.cs" },
            new[] { "Views", "Overlays", "BubbleOverlay.cs" },
            new[] { "Views", "Overlays", "ChaosFlashOverlay.cs" },
        })
        {
            var src = ReadAvalonia(rel);
            Assert.Contains("ScrolllerCreditChip.Hold(", src);
            Assert.Contains("ScrolllerCreditChip.Release(", src);
        }

        var flashWindow = ReadAvalonia("Views", "Overlays", "FlashOverlayWindow.cs");
        Assert.Contains("ScrolllerCreditRules.IsScrolllerMedia(", flashWindow);
        Assert.Contains("new ScrolllerCreditBadge", flashWindow);

        var assetsTab = ReadAvalonia("Views", "Tabs", "AssetsTabView.axaml");
        Assert.Contains("x:Name=\"TxtScrolllerCredit\"", assetsTab);
        var takeoverTab = ReadAvalonia("Views", "Tabs", "BambiTakeoverTabView.axaml");
        Assert.Contains("x:Name=\"TxtWallpaperCredit\"", takeoverTab);
    }

    [Fact]
    public void AvaloniaPanicOverWebPages_RoutesReadinessAndStopsEveryWebSurface()
    {
        var panicKeySrc = ReadAvalonia("Views", "Windows", "MainShellWindow.PanicKey.cs");
        Assert.Contains("frontGameReady: Route(true) != PanicPolicy.KeptEscapePage.None", panicKeySrc);
        Assert.Contains("fromPanicKey: fromPanicKey", panicKeySrc);
        Assert.Contains("PostKeptEscape()", panicKeySrc);

        var gameEscapeSrc = ReadAvalonia("Views", "Games", "GameWindow.Escape.cs");
        foreach (var page in new[]
        {
            "PanicPolicy.KeptEscapePage.Room",
            "PanicPolicy.KeptEscapePage.Race",
            "PanicPolicy.KeptEscapePage.Board",
            "PanicPolicy.KeptEscapePage.Breakout",
            "PanicPolicy.KeptEscapePage.Dtrh",
            "PanicPolicy.KeptEscapePage.Arcademy",
            "PanicPolicy.KeptEscapePage.Glassroad",
            "PanicPolicy.KeptEscapePage.Goon",
            "PanicPolicy.KeptEscapePage.Counter",
            "PanicPolicy.KeptEscapePage.Tc",
        })
        {
            Assert.Contains(page, gameEscapeSrc);
        }

        var surfaceIds = PanicSurfaces.All.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var webSurface in new[] { "games", "scrolller-web", "browser-media", "intake", "dressing-room", "rain-wardrobe" })
            Assert.Contains(webSurface, surfaceIds);
    }

    private static string ReadAvalonia(params string[] parts)
    {
        var path = Path.Combine(new[] { SourceRoots.RepoRoot, "CCP.Avalonia" }.Concat(parts).ToArray());
        Assert.True(File.Exists(path), "missing Avalonia source: " + path);
        return File.ReadAllText(path);
    }
}
