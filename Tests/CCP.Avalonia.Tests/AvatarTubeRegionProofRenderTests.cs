using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Services;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Desk proof for the tube's window region (desk run 1210d): draws her 3D tube headless with her real encrypted
/// pack, attached on main's left and right and detached, and for each frame writes the drawing, an overlay (outside the
/// region darkened, region with nothing painted in cyan) and the numbers the desk measured: her lit pixels outside the
/// region (clipped drawing: must be 0) and the region's pixels farther than 12 px from anything painted (dead region over
/// whatever lies under the tube). Runs only when CCP_TUBE_REGION_PROOF_DIR names a folder and CCP_AVATAR3D_PACK names her
/// pack, so CI skips it.</summary>
[Collection(RunsAloneCollection.Name)]
public class AvatarTubeRegionProofRenderTests
{
    [Fact]
    public Task DrawsTheRegionOverHerTube() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var dir = Environment.GetEnvironmentVariable("CCP_TUBE_REGION_PROOF_DIR");
        if (string.IsNullOrEmpty(dir)) Assert.Skip("CCP_TUBE_REGION_PROOF_DIR not set");
        var packDir = Environment.GetEnvironmentVariable("CCP_AVATAR3D_PACK");
        if (string.IsNullOrEmpty(packDir) || !File.Exists(Path.Combine(packDir, "pack.bin"))) Assert.Skip("CCP_AVATAR3D_PACK names no pack");
        if (Application.Current == null) AppBuilder.Configure<ConditioningControlPanel.Avalonia.App>().WithInterFont()
            .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
            .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        using var pack = Avatar3dTestPack.Use(packDir!);
        Directory.CreateDirectory(dir!);

        var root = Path.Combine(Path.GetTempPath(), "tube-region-proof-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var service = new SettingsService(Path.Combine(root, "settings.json"));
        service.Current.AvatarGeneration = "v2"; service.Current.AvatarEnabled = true; service.Current.AvatarTubeDetached = false;
        var (savedSettings, savedMod) = (CoreSettings.ServiceProvider, CoreMods.ActiveModIdProvider);
        CoreSettings.ServiceProvider = () => service; CoreMods.ActiveModIdProvider = () => "builtin-ccp-default";
        var main = new Window { Width = 1000, Height = 700, Position = new PixelPoint(2000, 200) };
        AvatarTubeWindow? tube = null;
        var notes = new System.Text.StringBuilder();
        long worstClipped = 0;
        try
        {
            main.Show();
            tube = new AvatarTubeWindow(main);
            tube.Show(); Dispatcher.UIThread.RunJobs();
            await tube.RefreshRainPlayback();
            for (int i = 0; i < 80 && !tube.Tube3dShowing; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(25); }
            Assert.True(tube.Tube3dShowing, "her 3D tube from the pack");

            async Task Shot(string name, int frames)
            {
                for (int k = 0; k < frames; k++)
                {
                    for (int i = 0; i < 12; i++) { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); await Task.Delay(25); }
                    tube!.ApplyInputShape();
                    HeadlessRendering.RenderLiveTree(tube);
                    // with its alpha (the window's own capture is composed on black): a pixel is painted when its alpha is
                    using var frame = new global::Avalonia.Media.Imaging.RenderTargetBitmap(
                        new PixelSize((int)Math.Ceiling(tube.ClientSize.Width), (int)Math.Ceiling(tube.ClientSize.Height)));
                    frame.Render(tube);
                    var raw = Path.Combine(dir!, $"{name}-{k}.png");
                    frame.Save(raw);
                    var region = tube.DockRegion;
                    worstClipped = Math.Max(worstClipped, Measure(raw, region, Path.Combine(dir!, $"{name}-{k}-region.png"), $"{name}-{k}", notes));
                }
            }

            await Shot("01-attached-left", 2);
            main.Position = new PixelPoint(0, 200); Dispatcher.UIThread.RunJobs(); tube.UpdatePosition();
            await Shot("02-attached-right", 2);
            main.Position = new PixelPoint(2000, 200); Dispatcher.UIThread.RunJobs();
            tube.Detach(); Dispatcher.UIThread.RunJobs();
            await tube.Tube3dSettled;
            await Shot("03-detached", 6);
            notes.AppendLine($"worst lit pixels outside the region: {worstClipped}");
            File.WriteAllText(Path.Combine(dir!, "region-notes.txt"), notes.ToString());
        }
        finally
        {
            tube?.Close(); main.Close(); Dispatcher.UIThread.RunJobs();
            CoreSettings.ServiceProvider = savedSettings; CoreMods.ActiveModIdProvider = savedMod;
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
        Assert.Equal(0, worstClipped);
    });

    /// <summary>Lit = alpha above 8 (WPF's haze floor). Returns her lit pixels outside the region.</summary>
    private static long Measure(string rawPath, PixelRect[]? region, string overlayPath, string label, System.Text.StringBuilder notes)
    {
        using var bmp = SKBitmap.Decode(rawPath);
        int w = bmp.Width, h = bmp.Height;
        var lit = new bool[w * h];
        var inRegion = new bool[w * h];
        int lx0 = w, lx1 = -1, ly0 = h, ly1 = -1;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                bool on = bmp.GetPixel(x, y).Alpha > 8;
                lit[y * w + x] = on;
                if (on) { lx0 = Math.Min(lx0, x); lx1 = Math.Max(lx1, x); ly0 = Math.Min(ly0, y); ly1 = Math.Max(ly1, y); }
                inRegion[y * w + x] = region == null || TubeInputShape.Hits(region, x, y);
            }
        // lit dilated by 12 px (a box), to tell a region pixel near her paint from dead region
        const int R = 12;
        var rowNear = new bool[w * h];
        for (int y = 0; y < h; y++)
        {
            int last = -100000;
            for (int x = 0; x < w; x++) { if (lit[y * w + x]) last = x; if (x - last <= R) rowNear[y * w + x] = true; }
            last = 100000;
            for (int x = w - 1; x >= 0; x--) { if (lit[y * w + x]) last = x; if (last - x <= R) rowNear[y * w + x] = true; }
        }
        var near = new bool[w * h];
        for (int x = 0; x < w; x++)
        {
            int last = -100000;
            for (int y = 0; y < h; y++) { if (rowNear[y * w + x]) last = y; if (y - last <= R) near[y * w + x] = true; }
            last = 100000;
            for (int y = h - 1; y >= 0; y--) { if (rowNear[y * w + x]) last = y; if (last - y <= R) near[y * w + x] = true; }
        }
        long clipped = 0, dead = 0, area = 0;
        int rx0 = w, rx1 = -1;
        using var overlay = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                var c = bmp.GetPixel(x, y);
                // over a mid grey, so clear pixels show
                byte Mix(byte v, byte a) => (byte)((v * a + 96 * (255 - a)) / 255);
                var px = new SKColor(Mix(c.Red, c.Alpha), Mix(c.Green, c.Alpha), Mix(c.Blue, c.Alpha));
                if (inRegion[i])
                {
                    area++; rx0 = Math.Min(rx0, x); rx1 = Math.Max(rx1, x);
                    if (!near[i]) { dead++; px = new SKColor((byte)(px.Red / 2), (byte)((px.Green + 255) / 2), (byte)((px.Blue + 255) / 2)); }
                }
                else
                {
                    if (lit[i]) { clipped++; px = new SKColor(255, 0, 0); }
                    else px = new SKColor((byte)(px.Red / 3), (byte)(px.Green / 3), (byte)(px.Blue / 3));
                }
                overlay.SetPixel(x, y, px);
            }
        using (var png = overlay.Encode(SKEncodedImageFormat.Png, 100)) File.WriteAllBytes(overlayPath, png.ToArray());
        notes.AppendLine($"{label}: {w}x{h} px, region {(region == null ? "whole window" : region.Length + " rects")}, region x {rx0}..{rx1}, lit x {lx0}..{lx1} y {ly0}..{ly1}, "
            + $"lit outside region {clipped}, region px {area}, region px over 12 px from any paint {dead}");
        return clipped;
    }
}
