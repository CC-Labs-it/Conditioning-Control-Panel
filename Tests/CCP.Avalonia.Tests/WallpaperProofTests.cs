using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls.Studio;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Controls.Preview;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.WallpaperEngine;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Lane h5 (2026-12-09): the Static collage really composes on this head (Core's CollageComposer is compiled against
/// SkiaSharp 2.88 and runs on the head's 3.119 natives, blur and sharpen filters included), and proof stills of the
/// page with the engine up, the open Studio door and a built collage per layout. Stills go to
/// C:/Projects/ccp-p9-proof/h5/ when that folder's parent exists. The test pictures are drawn here in code: the
/// collage reads the user's own selected images, and no Scrolller copy may be kept past a day.
/// </summary>
public sealed class WallpaperProofTests
{
    private const string ProofDir = "C:/Projects/ccp-p9-proof/h5";

    private static void EnsureApp()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .WithInterFont()
                .With(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
                .ConfigureFonts(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private static void Save(Window w, string name)
    {
        if (!Directory.Exists("C:/Projects")) return;
        Directory.CreateDirectory(ProofDir);
        var size = new PixelSize((int)Math.Ceiling(w.Bounds.Width), (int)Math.Ceiling(w.Bounds.Height));
        using var rtb = new RenderTargetBitmap(size, new Vector(96, 96));
        rtb.Render(w);
        rtb.Save(Path.Combine(ProofDir, name));
    }

    /// <summary>Pictures with a subject, a sky and a floor, in several shapes (portrait, landscape, square), so the
    /// collage's focus crop, feathering and hero choice all have something real to work on.</summary>
    internal static List<string> PaintPictures(string dir, int count)
    {
        Directory.CreateDirectory(dir);
        var files = new List<string>();
        var rng = new Random(7);
        var sizes = new[] { (900, 1200), (1400, 900), (1000, 1000), (800, 1280), (1600, 1000) };
        for (int i = 0; i < count; i++)
        {
            var (w, h) = sizes[i % sizes.Length];
            using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
            var c = surface.Canvas;
            var hue = (i * 47) % 360;
            var sky = SKColor.FromHsv(hue, 55, 95);
            var floor = SKColor.FromHsv((hue + 40) % 360, 70, 45);
            using (var paint = new SKPaint())
            {
                paint.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, h), new[] { sky, floor }, SKShaderTileMode.Clamp);
                c.DrawRect(0, 0, w, h, paint);
            }
            using (var sun = new SKPaint { IsAntialias = true, Color = SKColor.FromHsv((hue + 180) % 360, 40, 100).WithAlpha(220) })
                c.DrawCircle(w * (0.25f + 0.5f * (float)rng.NextDouble()), h * 0.3f, Math.Min(w, h) * 0.12f, sun);
            using (var hill = new SKPaint { IsAntialias = true, Color = SKColor.FromHsv((hue + 90) % 360, 60, 35) })
            using (var path = new SKPath())
            {
                path.MoveTo(0, h * 0.75f);
                path.CubicTo(w * 0.3f, h * 0.55f, w * 0.6f, h * 0.9f, w, h * 0.65f);
                path.LineTo(w, h);
                path.LineTo(0, h);
                path.Close();
                c.DrawPath(path, hill);
            }
            using (var figure = new SKPaint { IsAntialias = true, Color = SKColor.FromHsv((hue + 300) % 360, 80, 90) })
            {
                float fx = w * 0.5f, fy = h * 0.6f, r = Math.Min(w, h) * 0.08f;
                c.DrawCircle(fx, fy - r * 2.2f, r, figure);
                c.DrawRoundRect(new SKRect(fx - r * 1.2f, fy - r, fx + r * 1.2f, fy + r * 2.5f), r * 0.6f, r * 0.6f, figure);
            }
            var file = Path.Combine(dir, $"picture-{i + 1:00}.png");
            using (var image = surface.Snapshot())
            using (var data = image.Encode(SKEncodedImageFormat.Png, 90))
            using (var fs = File.Create(file))
                data.SaveTo(fs);
            files.Add(file);
        }
        return files;
    }

    [Theory]
    [InlineData(CollageLayout.SideHero)]
    [InlineData(CollageLayout.CenterHero)]
    [InlineData(CollageLayout.FillerOnly)]
    public void A_collage_composes_on_this_heads_SkiaSharp_in_every_layout(CollageLayout layout)
    {
        var root = Directory.CreateTempSubdirectory("ccp-wp-proof-").FullName;
        var was = CollageComposer.PrimaryScreenProvider;
        CollageComposer.PrimaryScreenProvider = () => (1920, 1080);
        try
        {
            var pictures = PaintPictures(Path.Combine(root, "images"), 14);
            var file = CollageComposer.Compose(pictures, root, "#E84393", "#08080C", layout);
            Assert.NotNull(file);
            Assert.StartsWith("ccp_collage_", Path.GetFileName(file));
            using var bmp = SKBitmap.Decode(file);
            Assert.Equal(1920, bmp.Width);
            Assert.Equal(1080, bmp.Height);
            // Not a blank canvas: many distinct colours across the picture.
            var colours = new HashSet<uint>();
            for (int y = 0; y < bmp.Height; y += 37)
                for (int x = 0; x < bmp.Width; x += 37)
                    colours.Add((uint)bmp.GetPixel(x, y) & 0xF0F0F0F0);
            Assert.True(colours.Count > 60, $"only {colours.Count} colours");
            if (Directory.Exists("C:/Projects"))
            {
                Directory.CreateDirectory(ProofDir);
                File.Copy(file!, Path.Combine(ProofDir, $"collage-{layout}.jpg"), overwrite: true);
            }
        }
        finally
        {
            CollageComposer.PrimaryScreenProvider = was;
            Directory.Delete(root, true);
        }
    }

    private sealed class FakeDesk : IWallpaperPlatform
    {
        public string? Capture() => "own";
        public string? CaptureForCollage() => "own";
        public bool Apply(string path) => true;
        public bool Apply(string path, WallpaperFit fit) => true;
        public bool Restore(string snapshot) => true;
    }

    [Fact]
    public Task Proof_the_page_with_the_engine_up_and_the_door_in_the_Studio_rack() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureApp();
        EffectPreview.GateOverride = () => (MotionLevel.Full, false, true, true);
        var settingsPath = Path.Combine(CorePaths.UserData, "settings.json");
        var saved = File.Exists(settingsPath) ? File.ReadAllBytes(settingsPath) : null;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var root = Directory.CreateTempSubdirectory("ccp-wp-page-").FullName;
        var previousHost = WallpaperHead.Service;
        var previousDoor = SettingsPaletteIndex.WallpaperDoorAvailableProvider;
        var previousCanvas = CollageComposer.PrimaryScreenProvider;
        try
        {
            var s = service.Current;
            s.CollageWallpaperEnabled = true;
            s.CollageMode = WallpaperMode.Static;
            s.CollageWallpaperRotate = true;
            s.CollageWallpaperIntervalSeconds = 90;
            s.PerformanceMode = false;
            CollageComposer.PrimaryScreenProvider = () => (1920, 1080);
            var pictures = PaintPictures(Path.Combine(root, "images", "beach"), 8);
            var host = new WallpaperHost(new FakeDesk())
            {
                EngineRunning = () => true,
                CollageOutputDir = () => root,
                SelectionSnapshot = () => new CollageSources.Selection { AssetsRoot = root, ImagesRoot = Path.Combine(root, "images") },
            };
            WallpaperHead.Service = host;
            host.StartCollage();
            await host.LastCompose;
            await host.WhenIdle;
            Assert.NotNull(host.CurrentSavableWallpaper());

            var page = new WallpaperFeatureControl();
            var w = new Window { Width = 1100, Height = 700, Content = new ScrollViewer { Content = page, Padding = new Thickness(2, 0, 14, 10) } };
            w.Show();
            Dispatcher.UIThread.RunJobs();
            try
            {
                Assert.True(page.FindControl<Button>("BtnWpSave")!.IsEnabled, "a collage of ours is up, so Save can copy it");
                var preview = page.FindControl<EffectPreview>("Preview")!;
                if (preview.SceneInstance is { } scene) for (int i = 0; i < 60; i++) scene.Tick(0.05);
                preview.InvalidateVisual();
                Dispatcher.UIThread.RunJobs();
                Save(w, "page-static-engine-up.png");
            }
            finally { w.Close(); }

            SettingsPaletteIndex.WallpaperDoorAvailableProvider = () => true;
            var rack = new StudioTabView();
            var rackWindow = new Window { Width = 1280, Height = 860, Content = rack };
            rackWindow.Show();
            Dispatcher.UIThread.RunJobs();
            try
            {
                var panel = rack.FindControl<WallpaperFeatureControl>("PanelWallpaper")!;
                Assert.Contains(panel, rack.HostedFeaturePanels);
                Save(rackWindow, "studio-rack-door-open.png");
            }
            finally { rackWindow.Close(); }

            host.StopCollage();
            await host.WhenIdle;
        }
        finally
        {
            WallpaperHead.Service = previousHost;
            SettingsPaletteIndex.WallpaperDoorAvailableProvider = previousDoor;
            CollageComposer.PrimaryScreenProvider = previousCanvas;
            EffectPreview.GateOverride = null;
            service.SealForReset();
            if (saved is null) File.Delete(settingsPath); else File.WriteAllBytes(settingsPath, saved);
            try { Directory.Delete(root, true); } catch { }
        }
    });
}
