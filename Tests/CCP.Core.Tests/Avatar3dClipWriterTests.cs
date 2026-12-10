using System;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Services.Companion;
using SkiaSharp;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// A clip baked on the player's PC is an animated WebP in the shipped set's shape (384x618, one frame per bake frame at
/// 15 fps, real alpha), so the tube's player decodes it exactly as her shipped clips (SKCodec, frame by frame).
/// </summary>
public sealed class Avatar3dClipWriterTests
{
    private const int W = 384, H = 618;

    /// <summary>A frame with an opaque block at (x, y) and a half-clear block under it, the rest transparent.</summary>
    private static byte[] Frame(int x, int y, byte r)
    {
        var f = new byte[W * H * 4];
        void Block(int x0, int y0, int w, int h, byte a)
        {
            for (int j = y0; j < y0 + h; j++)
                for (int i = x0; i < x0 + w; i++)
                {
                    int o = (j * W + i) * 4;
                    f[o] = r; f[o + 1] = 40; f[o + 2] = 200; f[o + 3] = a;
                }
        }
        Block(x, y, 60, 80, 255);
        Block(x, y + 80, 60, 40, 128);
        return f;
    }

    [Fact]
    public void FrameTimesAddUpToTheShippedClipsLength()
    {
        var d = Avatar3dClipWriter.FrameDurations(147, 15);
        Assert.Equal(9800, d.Sum());                 // idle.webp: 147 frames, 9800 ms
        Assert.All(d, ms => Assert.InRange(ms, 66, 67));
        Assert.Equal(4267, Avatar3dClipWriter.FrameDurations(64, 15).Sum());   // giggle.webp
    }

    [Fact]
    public void TheAlphaBoxStartsOnEvenCoordinates()
    {
        var f = Frame(101, 51, 255);
        var box = Avatar3dClipWriter.AlphaBox(f, W, H)!.Value;
        Assert.Equal((100, 50, 61, 121), box);
        Assert.Null(Avatar3dClipWriter.AlphaBox(new byte[W * H * 4], W, H));
    }

    [Fact]
    public void AClipDecodesFrameByFrameWithItsAlphaAndTimes()
    {
        var writer = new Avatar3dClipWriter(W, H, 15);
        writer.AddFrame(Frame(100, 300, 250));
        writer.AddFrame(Frame(200, 100, 20));
        writer.AddFrame(new byte[W * H * 4]);         // an empty frame still counts
        var bytes = writer.Build();

        using var codec = SKCodec.Create(new MemoryStream(bytes));
        Assert.NotNull(codec);
        Assert.Equal(SKEncodedImageFormat.Webp, codec.EncodedFormat);
        Assert.Equal(new SKSizeI(W, H), codec.Info.Size);
        Assert.Equal(3, codec.FrameCount);
        Assert.Equal(new[] { 67, 66, 67 }, codec.FrameInfo.Select(fi => fi.Duration).ToArray());
        Assert.Equal(-1, codec.RepetitionCount);      // Skia: -1 = loops for ever (ANIM loop count 0)

        var info = new SKImageInfo(W, H, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        SKColor At(int frame, int x, int y)
        {
            using var bmp = new SKBitmap(info);
            Assert.Equal(SKCodecResult.Success, codec.GetPixels(info, bmp.GetPixels(), new SKCodecOptions(frame)));
            return bmp.GetPixel(x, y);
        }
        var solid = At(0, 130, 340);
        Assert.Equal(255, solid.Alpha);
        Assert.InRange(solid.Red, 230, 255);
        Assert.InRange(At(0, 130, 400).Alpha, 110, 146);   // the half-clear block keeps its alpha
        Assert.Equal(0, At(0, 10, 10).Alpha);
        Assert.Equal(0, At(1, 130, 340).Alpha);            // frame 2 replaced frame 1: nothing left behind
        Assert.InRange(At(1, 230, 140).Red, 0, 50);
        Assert.Equal(0, At(2, 230, 140).Alpha);
    }

    [Fact]
    public void AFrameOfTheWrongSizeIsRefused()
    {
        var writer = new Avatar3dClipWriter(W, H, 15);
        Assert.Throws<ArgumentException>(() => writer.AddFrame(new byte[10]));
        Assert.Throws<InvalidOperationException>(() => writer.Build());
    }
}
