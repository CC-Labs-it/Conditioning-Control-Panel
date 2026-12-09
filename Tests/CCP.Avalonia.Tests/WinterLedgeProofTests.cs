using System;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.Season;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Headless stills of the panel's ledge snow for lane G5 (set <c>CCP_SNOW_PROOF</c> to a folder, otherwise it returns at
/// once): the real panel window with fresh caps, the same after a pointer stroke along the deepest cap, and after the
/// caps were cleared and 20 s of snowfall built them back. Each still also writes a 2x crop around that cap.
/// </summary>
public sealed class WinterLedgeProofTests
{
    [Fact]
    public void Panel_ledges_fresh_ploughed_and_built_up_stills_when_asked() => AvaloniaTestDispatcher.Run(() =>
    {
        var dir = Environment.GetEnvironmentVariable("CCP_SNOW_PROOF");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        var s = CoreSettings.Current; (s.WinterLook, s.WinterSnowfall, s.WinterHeavySnow, s.GentleVisuals) = (true, true, false, false);
        WinterSeason.AllowAmbientLoopsProvider = () => true;
        var win = new MainShellWindow { Width = 1100, Height = 780 };
        try
        {
            win.Show(); Dispatcher.UIThread.RunJobs();
            var layer = win.FindControl<Grid>("RootGrid")!.Children.OfType<WinterLayer>().Single();
            double now = 50; layer.Clock = () => now;
            layer.Wake(show: true);
            for (int i = 0; i < 90; i++) { now += 1 / 30.0; layer.Tick(1 / 30f); Dispatcher.UIThread.RunJobs(); }
            var ledges = layer.Ledges;
            Assert.NotEmpty(ledges);
            var deep = ledges.Where(l => l.Shown && l.Width > 120).OrderByDescending(l => l.Mean()).First();
            Save(win, dir, "1-fresh-caps", deep);

            // a pointer stroke along the deepest cap, left to right at 540 DIP/s, 4 DIP above its edge
            float x = deep.X0 + 10; layer.PointerAt(x, deep.Y - 4);
            while (x < deep.X0 + deep.Width * 0.7f) { now += 1 / 30.0; x += 18; layer.PointerAt(x, deep.Y - 4); layer.Tick(1 / 30f); Dispatcher.UIThread.RunJobs(); }
            Save(win, dir, "2-after-cursor-pass", deep);

            // move the pointer away, strip every cap to a thin dusting, then 20 s of snowfall land on them
            layer.PointerAt(deep.X0, deep.Y - 300);
            foreach (var l in layer.Ledges) { for (int i = 0; i < l.H.Length; i++) l.H[i] *= 0.15f; l.Version++; l.Urgent = true; }
            for (int i = 0; i < 600; i++) { now += 1 / 30.0; layer.Tick(1 / 30f); if (i % 30 == 0) Dispatcher.UIThread.RunJobs(); }
            Dispatcher.UIThread.RunJobs();
            File.WriteAllText(Path.Combine(dir, "3-built-up.txt"), $"caps after 20 s: mean {deep.Mean():F2} of max {deep.MaxH:F1} on the deepest, coverage {deep.Coverage():P0}, melts in flight {layer.Melts}\n");
            Save(win, dir, "3-built-up-after-snowfall", deep);
        }
        finally { win.Close(); Dispatcher.UIThread.RunJobs(); }
    });

    private static void Save(Window win, string dir, string name, SnowLedge focus)
    {
        Dispatcher.UIThread.RunJobs();
        using var frame = win.CaptureRenderedFrame()!;
        string full = Path.Combine(dir, name + ".png");
        frame.Save(full);
        using var bmp = SKBitmap.Decode(full);
        if (bmp == null) return;
        float sc = bmp.Width / (float)win.Bounds.Width;
        var src = SKRect.Create(Math.Max(0, (focus.X0 - 30) * sc), Math.Max(0, (focus.Y - 60) * sc), Math.Min(bmp.Width, (focus.Width + 60) * sc), 120 * sc);
        int w = (int)(src.Width * 2 / sc), h = (int)(src.Height * 2 / sc);
        using var surf = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High };
        surf.Canvas.DrawBitmap(bmp, src, SKRect.Create(0, 0, w, h), paint);
        using var img = surf.Snapshot(); using var data = img.Encode(SKEncodedImageFormat.Png, 90);
        using var fs = File.Create(Path.Combine(dir, name + "-crop2x.png")); data.SaveTo(fs);
    }
}
