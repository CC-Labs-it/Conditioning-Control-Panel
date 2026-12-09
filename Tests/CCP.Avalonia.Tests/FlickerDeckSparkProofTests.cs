using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Proof stills of the Flicker Deck's flip puff and break sparks over a bright shipped picture
/// (WPF FlashLayer.DrawDeckPuff :1354 and DrawDeckShards :1378). Writes only when CCP_DECK_PROOF_DIR is set.</summary>
public sealed partial class FlickerDeckOverlayTests
{
    [Fact]
    public Task Deck_spark_proof_stills() => OnUi((_, clock) =>
    {
        var dir = Environment.GetEnvironmentVariable("CCP_DECK_PROOF_DIR");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        var tag = Environment.GetEnvironmentVariable("CCP_DECK_PROOF_TAG") ?? "now";
        var art = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Here())!, "..", "..", "Assets", "features", "Pink_filter.png"));
        Bitmap Bright()
        {
            using var stream = File.OpenRead(art);
            return Bitmap.DecodeToWidth(stream, W);
        }
        FlashOverlay.DeckPicture = (_, _) => Task.FromResult<(Bitmap, string)?>((Bright(), "next.png"));
        var w = new FlashOverlayWindow(Bright(), "first.png");
        w.MakeClickable(() => FlashOverlay.Pop(w), () => FlashOverlay.DeckPress(w));
        var rect = new PixelRect(400, 300, W, H);
        var pad = FlashOverlay.AttachDeck(w, rect, 1, clickable: true);
        (w.Width, w.Height, w.Position) = (W + 2 * pad, H + 2 * pad, new PixelPoint(400 - pad, 300 - pad));
        FlashOverlay.Active.Add((w, rect));
        w.Closed += (_, _) => FlashOverlay.Active.RemoveAll(e => e.Window == w);
        w.Show();
        w.UpdateLayout();
        var deck = w.Deck!;
        deck.BreakAt = 3;
        w.MouseDown(new Point(w.Width / 2, w.Height / 2), MouseButton.Left);
        // The probe steps the deck by hand: a real deck timer tick inside a capture would read dt 0 on the test clock.
        (typeof(FlashOverlay).GetField("_deckTimer", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .GetValue(null) as global::Avalonia.Threading.DispatcherTimer)?.Stop();
        var shots = 0;
        for (var i = 0; i < 80 && shots < 3; i++)
        {
            Tick(clock, 0.02);
            if (w.DeckSparkLayer == null) continue;
            clock.Now += TimeSpan.TicksPerMillisecond;   // a deck timer tick inside the capture must not read dt 0
            using var frame = w.CaptureRenderedFrame();
            frame?.Save(Path.Combine(dir, $"deck-puff-{tag}-{++shots}.png"));
            Tick(clock, 0.04);
        }
        for (var i = 0; i < 60 && deck.Busy; i++) Tick(clock, 0.02);
        deck.Flips = 2;
        Tick(clock, 0.05);
        w.MouseDown(new Point(w.Width / 2, w.Height / 2), MouseButton.Left);
        clock.Now += TimeSpan.TicksPerSecond / 8;
        w.ExitFrame();
        using (var frame = w.CaptureRenderedFrame())
            frame?.Save(Path.Combine(dir, $"deck-break-{tag}.png"));
    });

    /// <summary>WPF FlashLayer.cs:1357-1368: a spark adds its light to the picture under it (SKBlendMode.Plus), so half-lit
    /// white over mid grey reaches full white; the crack's dust is painted over (SrcOver) and only tints it.</summary>
    [Fact]
    public void Spark_light_is_added_and_dust_is_painted_over()
    {
        byte Centre(bool additive)
        {
            using var bmp = new SkiaSharp.SKBitmap(9, 9, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul);
            using var canvas = new SkiaSharp.SKCanvas(bmp);
            canvas.Clear(new SkiaSharp.SKColor(128, 128, 128));
            var dots = new DeckSparkDots(1);
            dots.Add(4.5, 4.5, 3, new SkiaSharp.SKColor(255, 255, 255, 128), additive);
            DeckSparkDots.Paint(canvas, dots.Dots);
            canvas.Flush();
            return bmp.GetPixel(4, 4).Red;
        }
        Assert.True(Centre(additive: true) >= 250, $"added light should saturate ({Centre(true)})");
        Assert.InRange(Centre(additive: false), 185, 197);   // 128 + (255 - 128) x 0.5
    }

    private static string Here([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;
}
