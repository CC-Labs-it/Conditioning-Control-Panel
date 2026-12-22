using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services.WallpaperEngine;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>A photo stored sideways or mirrored shows upright: 160x80, red in its top left quarter.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class ExifOrientationTests
{
    private const int W = 160, H = 80;

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)]
    [InlineData(5)] [InlineData(6)] [InlineData(7)] [InlineData(8)]
    public Task Every_orientation_shows_upright(int orientation) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var s = CoreSettings.Current;
        var (source, oldRoot) = (s.MediaSource, CorePaths.EffectiveAssetsProvider);
        var root = Directory.CreateTempSubdirectory("ccp-exif-").FullName;
        try
        {
            var path = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "images")).FullName, "photo.jpg");
            SKColor Stored(int x, int y)
            {
                var (u, v) = orientation switch   // stored pixel to upright pixel (EXIF 2.3, tag 0x0112)
                {
                    2 => (W - 1 - x, y), 3 => (W - 1 - x, H - 1 - y), 4 => (x, H - 1 - y), 5 => (y, x),
                    6 => (W - 1 - y, x), 7 => (W - 1 - y, H - 1 - x), 8 => (y, H - 1 - x), _ => (x, y),
                };
                return u < W / 2 && v < H / 2 ? new SKColor(230, 20, 20) : new SKColor(20, 220, 40);
            }
            var swapped = orientation >= 5;
            File.WriteAllBytes(path, WebAssetServerTests.MakeExifJpeg(swapped ? H : W, swapped ? W : H, orientation, Stored));

            CorePaths.EffectiveAssetsProvider = () => root;
            s.MediaSource = "local";
            var screen = MultiMonitorResultTests.MakeScreen(1.0, new PixelRect(0, 0, 1920, 1080), new PixelRect(0, 0, 1920, 1080), true);
            var flash = Assert.Single(await FlashOverlay.LoadPicturesAsync(1, new[] { screen }, new[] { 0 }, s, new List<PixelRect>(), null));
            Assert.Equal(2.0, flash.Rect.Width / (double)flash.Rect.Height, 1);
            AssertUpright(flash.Bitmap);
            AssertUpright(Assert.Single(BubbleOverlay.DecodeTeaseFace(path, 100, true).Frames));
            using (var stream = File.OpenRead(path)) AssertUpright(UprightBitmap.DecodeToWidth(stream, 100));
            using (var stream = File.OpenRead(path))
            {
                var small = UprightBitmap.DecodeFit(stream, 892, 560);
                Assert.Equal(new PixelSize(W, H), small.PixelSize);
                AssertUpright(small);
            }
            using (var stream = File.OpenRead(path))
            {
                var scaled = UprightBitmap.DecodeFit(stream, 110, 50);
                Assert.Equal(new PixelSize(100, 50), scaled.PixelSize);
                AssertUpright(scaled);
            }

            using var collage = CollageComposer.DecodeRepresentativeFrame(path);
            Assert.Equal((W, H), (collage!.Width, collage.Height));
            AssertCorners(collage.GetPixel);
        }
        finally
        {
            FlashOverlay.CloseAll(final: false);
            (s.MediaSource, CorePaths.EffectiveAssetsProvider) = (source, oldRoot);
            Directory.Delete(root, true);
        }

        void AssertUpright(Bitmap bitmap)
        {
            using (bitmap)
            {
                Assert.Equal(2.0, bitmap.PixelSize.Width / (double)bitmap.PixelSize.Height, 1);
                using var png = new MemoryStream();
                bitmap.Save(png);
                using var pixels = SKBitmap.Decode(png.ToArray());
                AssertCorners((x, y) => pixels.GetPixel(x * pixels.Width / W, y * pixels.Height / H));
            }
        }

        static void AssertCorners(Func<int, int, SKColor> at)
        {
            Assert.True(at(20, 10).Red > 160, "top left is not red");
            foreach (var (x, y) in new[] { (140, 10), (20, 70), (140, 70) })
                Assert.True(at(x, y).Green > 160, $"({x},{y}) is not green");
        }
    });

    /// <summary>The tile keeps the upright shape, so nothing of a sideways photo is cropped away.</summary>
    [Fact]
    public void The_dynamic_wallpaper_sizes_tiles_for_the_upright_photo()
    {
        var root = Directory.CreateTempSubdirectory("ccp-exif-dyn-").FullName;
        try
        {
            var images = Directory.CreateDirectory(Path.Combine(root, "images")).FullName;
            for (var i = 0; i < 12; i++)   // stored 80x160, upright 160x80
                File.WriteAllBytes(Path.Combine(images, i + ".jpg"), WebAssetServerTests.MakeExifJpeg(H, W, 6, (_, _) => SKColors.Red));
            var input = new DynamicBuildInput { Layout = CollageLayout.FillerOnly, AccentHex = "#E84393", BackgroundHex = "#08080C", Monitors = { (0, 0, 1280, 720) } };   // a hero has a fixed box
            input.SetSourcesForTests(root, images);
            using var set = new DynamicCollageBuilder<SKImage>((surface, _, _) => surface.Snapshot()).Build(input, System.Threading.CancellationToken.None);
            var tiles = Assert.Single(set!.Screens).Tiles;
            Assert.NotEmpty(tiles);
            Assert.All(tiles, t => Assert.True(t.BakeW > t.BakeH, $"{t.BakeW}x{t.BakeH} tile for a landscape photo"));
        }
        finally { Directory.Delete(root, true); }
    }
}
