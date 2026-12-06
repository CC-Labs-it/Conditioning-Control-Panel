using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ConditioningControlPanel.Controls;
using ConditioningControlPanel.Services.Season;
using SkiaSharp;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// Winter, owner 2026-12-01 after playing the preview: the hat on the panel's title-bar heart was cut by the window
/// edge ("quite bad", "put it on top of the croupier emi"), and the light string hung a bulb right in front of the
/// croupier EMI on the Sparkles wallet. The croupier now wears the pixel hat over her visor, off her glass, and the
/// top string leaves a gap over the whole wallet pill (EMI, SHOP, the number). Set CCP_WINTER_HAT_DUMP to a folder to also write the stills (the title bar
/// and header with the hat and the lights, a close-up, and the old string for comparison).
/// </summary>
[Collection(CompanionWpfRenderCollection.Name)]
public class WinterCroupierHatTests
{
    private const double CanvasW = 1585, TitleH = 36, RailW = 96;
    private const float P = SnowLedge.P;

    /// <summary>MascotFace in SparkleWallet.xaml: the glass the EmiFace draws on, in croupier canvas units.</summary>
    private static readonly Rect Face = new(320, 297, 389, 349);

    private static IEnumerable<Rect> HatCells()
    {
        var map = SantaHat.PixelMap;
        for (int y = 0; y < map.Length; y++)
            for (int x = 0; x < map[y].Length; x++)
                if (map[y][x] != '.')
                    yield return new Rect(WinterHats.CroupierHatOrigin.X + x * WinterHats.CroupierHatCell,
                        WinterHats.CroupierHatOrigin.Y + y * WinterHats.CroupierHatCell, WinterHats.CroupierHatCell, WinterHats.CroupierHatCell);
    }

    [Fact]
    public void The_hat_sits_inside_her_picture_and_off_her_glass()
    {
        var canvas = new Rect(0, 0, WinterHats.CroupierCanvas.Width, WinterHats.CroupierCanvas.Height);
        foreach (var c in HatCells())
        {
            Assert.True(canvas.Contains(c), $"hat cell {c} leaves her {canvas} canvas (the wallet would cut it)");
            Assert.False(c.IntersectsWith(Face), $"hat cell {c} covers her face {Face}");
        }
    }

    private static int GreenPixels(FrameworkElement host, Rect box, int k)
    {
        var rtb = new RenderTargetBitmap((int)Math.Ceiling(box.Width * k), (int)Math.Ceiling(box.Height * k), 96 * k, 96 * k, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
            dc.DrawRectangle(new VisualBrush(host) { Viewbox = box, ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill },
                null, new Rect(0, 0, box.Width, box.Height));
        rtb.Render(dv);
        var px = new byte[rtb.PixelWidth * rtb.PixelHeight * 4];
        rtb.CopyPixels(px, rtb.PixelWidth * 4, 0);
        int green = 0;
        for (int i = 0; i < px.Length; i += 4)
        {
            byte b = px[i], g = px[i + 1], r = px[i + 2], a = px[i + 3];
            if (a > 200 && g > r + 40 && g > b + 20) green++;
        }
        return green;
    }

    [Fact]
    public void The_croupier_wears_the_hat_over_her_visor()
    {
        Assert.True(PackUriBootstrap.Failure == null, PackUriBootstrap.Failure);
        WpfRenderHarness.OnStaThread(() =>
        {
            var wallet = new SparkleWallet();
            var host = new Grid { Background = new SolidColorBrush(Color.FromRgb(0x12, 0x0B, 0x1A)) };
            host.Children.Add(wallet);
            host.Measure(new Size(138, 29));
            host.Arrange(new Rect(0, 0, 138, 29));
            host.UpdateLayout();
            var croupier = Assert.IsType<Grid>(wallet.FindName("CroupierBody"));
            var box = croupier.TransformToAncestor(host).TransformBounds(new Rect(0, 0, croupier.ActualWidth, croupier.ActualHeight));
            int visorBefore = GreenPixels(host, box, 8);

            var hat = WinterHats.DressCroupier(croupier, always: true);
            host.UpdateLayout();
            Assert.Equal(Visibility.Visible, hat.Visibility);
            Assert.Equal(1.0, hat.Opacity, 3);
            Assert.True(hat.Pixel, "she is pixel art: the pixel hat");
            var face = (UIElement)wallet.FindName("MascotFace");
            Assert.Equal(croupier.Children.IndexOf(face) - 1, croupier.Children.IndexOf(hat));
            Assert.True(croupier.Children.IndexOf(hat) > croupier.Children.IndexOf((UIElement)wallet.FindName("WaveArm")));

            // one hat at a time: the Santa hat hides her green visor
            int visorAfter = GreenPixels(host, box, 8);
            Assert.True(visorBefore > 200, $"expected her green visor in the sprite, found {visorBefore} green pixels");
            Assert.True(visorAfter * 20 < visorBefore, $"the visor still shows under the hat: {visorAfter} of {visorBefore} green pixels");
        });
    }

    /// <summary>The Sparkles wallet pill (croupier EMI, SHOP, the number) in the panel at design size: title bar (36) over the real header bar in column 1.</summary>
    private static (Grid Root, Rect Wallet, Grid Header) Compose(bool hat)
    {
        var header = HeaderChromeRenderTests.BuildHeader();
        var headerRoot = (Grid)header.Parent;
        ((TextBlock)header.FindName("TxtPlayerTitle")).Text = "Basic Subject";
        ((TextBlock)header.FindName("TxtAccountChipName")).Text = "CodeBambi";
        ((TextBlock)header.FindName("ProfileBubbleInitials")).Text = "CB";
        var wallet = (SparkleWallet)header.FindName("HeaderSparkleWallet");
        wallet.SetBalance(1234);
        wallet.RefreshText();

        var root = new Grid { Width = CanvasW, Background = new SolidColorBrush(Color.FromRgb(0x12, 0x0B, 0x1A)) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(RailW) });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TitleH) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        // the title bar as MainWindow.xaml draws it: panel ground, a 2 px pink underline, the bare heart and the title
        var bar = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x14, 0x28)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x69, 0xB4)), BorderThickness = new Thickness(0, 0, 0, 2),
            Child = new TextBlock
            {
                Text = "\U0001F497  Conditioning Control Panel", Foreground = Brushes.White, FontSize = 13, FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0),
            },
        };
        Grid.SetColumnSpan(bar, 2);
        root.Children.Add(bar);
        Grid.SetRow(headerRoot, 1);
        Grid.SetColumn(headerRoot, 1);
        root.Children.Add(headerRoot);
        root.Measure(new Size(CanvasW, double.PositiveInfinity));
        root.Arrange(new Rect(0, 0, CanvasW, root.DesiredSize.Height));
        root.UpdateLayout();

        var croupier = (Grid)wallet.FindName("CroupierBody");
        if (hat) WinterHats.DressCroupier(croupier, always: true);
        root.UpdateLayout();
        var b = wallet.TransformToAncestor(root).TransformBounds(new Rect(0, 0, wallet.ActualWidth, wallet.ActualHeight));
        return (root, b, headerRoot);
    }

    /// <summary>The panel's top string as WinterLayer.RebuildStrings hangs it, for a window drawn at <paramref name="scale"/>.</summary>
    private static WinterLayer.LightString TopString(double scale, Rect croupier, bool gap)
    {
        float w = (float)(CanvasW * scale);
        float topY = (float)(TitleH * scale) - 1;
        var clear = gap ? new[] { SKRect.Create((float)(croupier.X * scale), (float)(croupier.Y * scale), (float)(croupier.Width * scale), (float)(croupier.Height * scale)) } : null;
        return WinterLayer.MakeString(0, w, topY, 22 * P, Math.Max(3, (int)Math.Round(w / 230.0)), 11, clear);
    }

    private static bool Hits(WinterLayer.LightString s, SKRect r) =>
        s.Bulbs.Any(b => WinterLayer.BulbFootprint(b.X, b.Y).IntersectsWith(r));

    [Fact]
    public void The_light_string_leaves_a_gap_over_the_whole_wallet_pill_at_every_window_size()
    {
        Assert.True(PackUriBootstrap.Failure == null, PackUriBootstrap.Failure);
        Rect croupier = Rect.Empty;
        WpfRenderHarness.OnStaThread(() => croupier = Compose(hat: true).Wallet);
        Assert.False(croupier.IsEmpty);
        // she stands under the string's first span, inside its sag
        Assert.InRange(croupier.Top, TitleH, TitleH + 22 * P);

        // the bug: without the gap a bulb hangs in front of her
        var old = TopString(1, croupier, gap: false);
        var her = SKRect.Create((float)croupier.X, (float)croupier.Y, (float)croupier.Width, (float)croupier.Height);
        Assert.True(Hits(old, her), "expected the old string to hang a bulb over her (else this test proves nothing)");

        // the window is a Viewbox: a resize or a DPI change scales her box and the string together
        foreach (double scale in new[] { 0.6, 0.75, 1.0, 1.25, 1.5, 2.0 })
        {
            var s = TopString(scale, croupier, gap: true);
            var box = SKRect.Create((float)(croupier.X * scale), (float)(croupier.Y * scale), (float)(croupier.Width * scale), (float)(croupier.Height * scale));
            Assert.False(Hits(s, box), $"at {scale}x a bulb still hangs over her {box}");
            Assert.Contains(s.Gaps, g => g.Contains(box));
            // only the pill's gap: the rest of the string keeps its bulbs
            var full = TopString(scale, croupier, gap: false);
            foreach (var gone in full.Bulbs.Where(b => !s.Bulbs.Any(k => k.X == b.X && k.Y == b.Y)))
                Assert.True(WinterLayer.BulbFootprint(gone.X, gone.Y).IntersectsWith(s.Gaps[0]), $"at {scale}x a bulb at {gone.X:0} left the string though it was clear of the pill");
        }
    }

    [Fact]
    public void Stills_of_the_title_bar_with_the_hat_and_the_lights()
    {
        if (Environment.GetEnvironmentVariable("CCP_WINTER_HAT_DUMP") is not { Length: > 0 } dir) return;
        Assert.True(PackUriBootstrap.Failure == null, PackUriBootstrap.Failure);
        Directory.CreateDirectory(dir);
        WpfRenderHarness.OnStaThread(() =>
        {
            var (root, croupier, _) = Compose(hat: true);
            const int k = 2;
            int pw = (int)(CanvasW * k), ph = (int)Math.Ceiling(root.ActualHeight * k);
            var rtb = new RenderTargetBitmap(pw, ph, 96 * k, 96 * k, PixelFormats.Pbgra32);
            rtb.Render(root);
            var px = new byte[pw * ph * 4];
            rtb.CopyPixels(px, pw * 4, 0);

            foreach (var (name, gap) in new[] { ("after", true), ("before", false) })
            {
                using var bmp = new SKBitmap(new SKImageInfo(pw, ph, SKColorType.Bgra8888, SKAlphaType.Premul));
                System.Runtime.InteropServices.Marshal.Copy(px, 0, bmp.GetPixels(), px.Length);
                using (var cv = new SKCanvas(bmp))
                {
                    cv.Scale(k, k);
                    WinterLayer.DrawStill(cv, new[] { TopString(1, croupier, gap) });
                    cv.Flush();
                }
                Save(bmp, Path.Combine(dir, $"titlebar-lights-{name}.png"));
                // a 3x close-up round the wallet: the hat and the gap
                var crop = SKRectI.Create((int)(60 * k), 0, (int)(260 * k), Math.Min(ph, (int)(90 * k)));
                using var sub = new SKBitmap(crop.Width * 3, crop.Height * 3, SKColorType.Bgra8888, SKAlphaType.Premul);
                using (var cv = new SKCanvas(sub))
                using (var img = SKImage.FromBitmap(bmp))
                using (var paint = new SKPaint { FilterQuality = SKFilterQuality.None })
                    cv.DrawImage(img, SKRect.Create(crop.Left, crop.Top, crop.Width, crop.Height), SKRect.Create(0, 0, sub.Width, sub.Height), paint);
                Save(sub, Path.Combine(dir, $"croupier-closeup-{name}.png"));
            }
            File.WriteAllText(Path.Combine(dir, "croupier-box.txt"), $"wallet pill box in the panel canvas: {croupier}");
        });
    }

    private static void Save(SKBitmap bmp, string path)
    {
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        using var fs = File.Create(path);
        data.SaveTo(fs);
    }
}
