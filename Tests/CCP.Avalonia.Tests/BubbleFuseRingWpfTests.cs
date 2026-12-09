using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF 7.4.5 draws a live bubble's fuse ring as a sibling of the sprite (BubbleService.cs:5165-5174, the default
/// compositor path BubbleLayer.cs:351-357): 5 DIP wide, radius half the bubble times 0.45 + 0.55 x fuse left, and the
/// sprite's breathe, channel shrink and pop scale never touch it (BubbleService.cs:4444-4457 scales only the image).</summary>
public sealed class BubbleFuseRingWpfTests
{
    // The capture may be Bgra or Rgba: a yellow has one outer channel high and the other low either way.
    private static bool IsRingYellow(byte c0, byte g, byte c2, byte a) =>
        a > 200 && Math.Max(c0, c2) > 235 && g is > 185 and < 230 && Math.Min(c0, c2) < 90;

    [Fact]
    public void Ring_pens_carry_wpf_widths()
    {
        Assert.Equal(5, BubbleOverlayWindow.FuseRingDip);
        Assert.Equal(4, BubbleOverlayWindow.TelegraphRingDip);
        Assert.Equal(5, BubbleOverlayWindow.RingPen(0xFFFFD228u, BubbleOverlayWindow.FuseRingDip).Thickness);
        Assert.Equal(4, BubbleOverlayWindow.RingPen(0xFFFFD228u, BubbleOverlayWindow.TelegraphRingDip).Thickness);
    }

    [Fact]
    public async Task Fuse_ring_keeps_its_size_while_the_sprite_shrinks()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            var saved = BubbleOverlay.Field.Bubbles.ToArray();
            var w = new BubbleOverlayWindow(0, new PixelRect(0, 0, 400, 300), 1) { Width = 400, Height = 300 };
            // Full fuse: yellow at full opacity. Scale 0.6 stands for the shrink under a hold (or a pop); WPF's ring ignores it.
            var b = new AmbientBubble
            {
                Screen = 0, X = 100, Y = 50, Size = 200, Scale = 0.6, HintSuppressed = true,
                FuseTotalMs = 4000, FuseRemainingMs = 4000,
                Spec = new EffectBubbleSpec { VariantId = "no-such-variant", IsLive = true, FuseMs = 4000, SizePx = 200 },
            };
            try
            {
                BubbleOverlay.Field.Bubbles.Clear();
                BubbleOverlay.Field.Bubbles.Add(b);
                w.Show();
                (w.Content as Control)!.InvalidateVisual();
                using var bmp = w.CaptureRenderedFrame()!;
                var dir = Environment.GetEnvironmentVariable("CCP_Y27_PROOF");
                if (!string.IsNullOrEmpty(dir)) { System.IO.Directory.CreateDirectory(dir); bmp.Save(System.IO.Path.Combine(dir, "fuse-ring-under-shrink.png")); }
                using var fb = bmp.Lock();
                var px = new byte[fb.RowBytes * fb.Size.Height];
                System.Runtime.InteropServices.Marshal.Copy(fb.Address, px, 0, px.Length);
                // Walk the row through the centre (200, 150) to the right and find the ring's yellow band.
                int row = 150 * fb.RowBytes, first = -1, last = -1;
                for (int x = 200; x < 400; x++)
                {
                    int i = row + x * 4;
                    if (!IsRingYellow(px[i], px[i + 1], px[i + 2], px[i + 3])) continue;
                    if (first < 0) first = x;
                    last = x;
                }
                Assert.True(first > 0, "no fuse ring pixels on the centre row");
                // WPF: centre line at 100 DIP from the centre, 5 wide, so the solid band runs about 298..302.
                Assert.InRange(first, 296, 299);
                Assert.InRange(last, 301, 304);
            }
            finally
            {
                w.Close();
                BubbleOverlay.Field.Bubbles.Clear();
                BubbleOverlay.Field.Bubbles.AddRange(saved);
            }
            return Task.CompletedTask;
        });
    }
}
