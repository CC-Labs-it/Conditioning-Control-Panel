using System;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The melt on this head's own SkiaSharp (3.119): the Core pump FX runs here as on the player's PC, and the real
/// host canvas (<see cref="UndertowCanvas.Draw"/>) stretches its frame. Pinned: the turbulence tile the warp reads
/// is byte for byte the one WPF's SkiaSharp 2.88 renders (the fingerprint <c>CCP.Core.Tests</c>
/// BrainDrainMeltStillsTests measures on 2.88, where the warp is compared with WPF's own chain), and the host draws
/// the frame as a plain bilinear stretch at the drain's draw alpha. Stills (CCP_TEST_EVIDENCE_DIR only): the
/// host's picture at low, middle and high intensity.
/// </summary>
public sealed class BrainDrainMeltProofTests
{
    private static readonly string? Evidence = Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR");
    private const int W = 1280, H = 720, D = 4, SW = W / D, SH = H / D;
    private const float Phase = 3.2f;
    /// <summary>FNV-1a of the premultiplied turbulence tile on SkiaSharp 2.88 (CCP.Core.Tests pins the same value).</summary>
    internal const ulong WpfNoiseFingerprint = 17231227396902879771UL;

    internal static ulong NoiseFingerprint()
    {
        const int T = BrainDrainLook.NoiseTilePx;
        float freq = BrainDrainLook.NoiseCellsPerTile / T;
        using var noise = SKShader.CreatePerlinNoiseTurbulence(freq, freq * BrainDrainLook.NoiseCellAspect,
            BrainDrainLook.NoiseOctaves, BrainDrainLook.NoiseSeed, new SKSizeI(T, T));
        using var bitmap = new SKBitmap(new SKImageInfo(T, T, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        using (var paint = new SKPaint { Shader = noise }) { canvas.Clear(SKColors.Transparent); canvas.DrawRect(0, 0, T, T, paint); }
        var bytes = new byte[T * T * 4];
        Marshal.Copy(bitmap.GetPixels(), bytes, 0, bytes.Length);
        ulong h = 14695981039346656037UL;
        foreach (var b in bytes) { h ^= b; h *= 1099511628211UL; }
        return h;
    }

    [Fact]
    public void TheNoiseTileIsWpfsOnThisHeadsSkia() => Assert.Equal(WpfNoiseFingerprint, NoiseFingerprint());

    private static void Desktop(SKCanvas c)
    {
        using var sky = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(W, H),
            new[] { new SKColor(0x2A, 0x24, 0x48), new SKColor(0x6B, 0x3A, 0x7A), new SKColor(0x1D, 0x5C, 0x78) }, SKShaderTileMode.Clamp);
        using (var bg = new SKPaint { Shader = sky }) c.DrawRect(0, 0, W, H, bg);
        using var p = new SKPaint { IsAntialias = true };
        using var font = new SKFont(SKTypeface.Default, 20);
        void Win(float x, float y, float w, float h, SKColor title)
        {
            p.Color = new SKColor(0xF4, 0xF1, 0xEA); c.DrawRoundRect(x, y, w, h, 8, 8, p);
            p.Color = title; c.DrawRoundRect(x, y, w, 34, 8, 8, p); c.DrawRect(x, y + 20, w, 14, p);
            p.Color = new SKColor(0x30, 0x30, 0x38);
            for (float ty = y + 66; ty < y + h - 14; ty += 28) c.DrawText("the quick brown fox jumps over the lazy dog", x + 18, ty, font, p);
        }
        Win(80, 70, 560, 360, new SKColor(0xE8, 0x5C, 0x9C));
        Win(700, 160, 500, 300, new SKColor(0x4C, 0xA8, 0xE0));
        Win(260, 450, 620, 230, new SKColor(0x7C, 0xC8, 0x6C));
        for (int i = 0; i < 9; i++)
        {
            p.Color = i % 2 == 0 ? new SKColor(0xF0, 0xB0, 0x40) : new SKColor(0x90, 0x30, 0x80);
            c.DrawCircle(1080, 560, 120 - i * 13, p);
        }
        p.Color = SKColors.White;
        for (int x = 0; x < W; x += 64) c.DrawRect(x, H - 24, 40, 6, p);
    }

    private static byte[] Pixels(SKImage image)
    {
        var info = new SKImageInfo(image.Width, image.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var px = new byte[image.Width * image.Height * 4];
        var h = GCHandle.Alloc(px, GCHandleType.Pinned);
        try { image.ReadPixels(info, h.AddrOfPinnedObject(), image.Width * 4, 0, 0); }
        finally { h.Free(); }
        return px;
    }

    [Theory]
    [InlineData(20)]
    [InlineData(60)]
    [InlineData(100)]
    public void TheHostStretchesTheMeltedFrameAtTheDrawAlpha(int intensity) => AvaloniaTestDispatcher.Run(() =>
    {
        using var deskSurface = SKSurface.Create(new SKImageInfo(W, H, SKColorType.Bgra8888, SKAlphaType.Premul));
        Desktop(deskSurface.Canvas);
        using var desk = deskSurface.Snapshot();
        using var smallSurface = SKSurface.Create(new SKImageInfo(SW, SH, SKColorType.Bgra8888, SKAlphaType.Premul));
        smallSurface.Canvas.DrawImage(desk, new SKRect(0, 0, SW, SH), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        using var raw = smallSurface.Snapshot();
        var frame = Pixels(raw);
        float sigma = BrainDrainLook.Sigma(intensity, D), amp = BrainDrainLook.MeltAmplitude(intensity, D);
        var melted = (byte[])frame.Clone();
        new BrainDrainFrameFx().Apply(melted, SW, SH, sigma, melt: true, amp, Phase, D);
        var blurred = (byte[])frame.Clone();
        BrainDrainFrameFx.Blur(blurred, SW, SH, sigma);
        int changed = 0;
        for (int i = 0; i < melted.Length; i++) if (melted[i] != blurred[i]) changed++;
        Assert.True(changed > melted.Length / 50, $"the melt left the frame almost untouched at {intensity} ({changed} bytes)");
        using var small = SKImage.FromPixelCopy(new SKImageInfo(SW, SH, SKColorType.Bgra8888, SKAlphaType.Opaque), melted, SW * 4);
        byte alpha = (byte)Math.Round(BrainDrainLook.AlphaFor(intensity) * 255);

        using var hostSurface = SKSurface.Create(new SKImageInfo(W, H, SKColorType.Bgra8888, SKAlphaType.Premul));
        hostSurface.Canvas.DrawImage(desk, 0, 0);
        var canvas = new UndertowCanvas(new PixelRect(0, 0, W, H), 1) { Alpha = alpha };
        canvas.SetFrame(SKImage.FromPixelCopy(small.PeekPixels()));
        Assert.True(canvas.Draw(hostSurface.Canvas));
        canvas.SetFrame(null);
        using var host = hostSurface.Snapshot();

        using var plainSurface = SKSurface.Create(new SKImageInfo(W, H, SKColorType.Bgra8888, SKAlphaType.Premul));
        plainSurface.Canvas.DrawImage(desk, 0, 0);
        using (var stretch = new SKPaint { Color = SKColors.White.WithAlpha(alpha) })
            plainSurface.Canvas.DrawImage(small, new SKRect(0, 0, W, H), new SKSamplingOptions(SKFilterMode.Linear), stretch);
        using var plain = plainSurface.Snapshot();
        var a = Pixels(host); var b = Pixels(plain);
        int off = 0;
        for (int i = 0; i < a.Length; i++) if (Math.Abs(a[i] - b[i]) > 2) off++;
        Assert.True(off < a.Length / 1000, $"the host's picture is not the plain stretch ({off} bytes off)");

        if (Evidence is not { Length: > 0 }) return;
        Directory.CreateDirectory(Evidence);
        using var png = host.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(Path.Combine(Evidence, $"BrainDrain-melt-{intensity}-host.png"), png.ToArray());
    });
}
