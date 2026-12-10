using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace ConditioningControlPanel.Services.Companion
{
    /// <summary>
    /// Turns the frames of one baked tube clip into the clip file the tube plays (owner pick 2026-12-10, "local bake on
    /// close"): an animated WebP with real alpha, the shipped set's shape (384x618 canvas, one frame per bake frame, the
    /// frame times of its fps adding up to the clip's length), so the tube's player (Avalonia RainClipPlayer) reads it
    /// exactly as it reads her shipped clips.
    /// <para>SkiaSharp writes only single pictures, so each frame is encoded on its own (lossy WebP with its alpha) at
    /// the size of what it shows (its alpha box, on even offsets), and the clip is put together here from those
    /// pictures' chunks: VP8X, ANIM, then one ANMF per frame that replaces its box and clears it after it has shown
    /// (no blending, dispose to background), so every frame stands on its own. The frames live only in memory; the
    /// clip's bytes go straight into her encrypted look pack (<see cref="Avatar3dLookCache"/>).</para>
    /// </summary>
    public sealed class Avatar3dClipWriter
    {
        /// <summary>WebP quality of a baked frame: near the shipped set's (q78 to q95 under a size cap).</summary>
        public const int DefaultQuality = 88;

        private readonly List<(int X, int Y, int W, int H, byte[] Chunks)> _frames = new();
        private readonly int _quality;

        public Avatar3dClipWriter(int width, int height, int fps, int quality = DefaultQuality)
        {
            if (width <= 0 || height <= 0 || width > 1 << 14 || height > 1 << 14) throw new ArgumentOutOfRangeException(nameof(width));
            if (fps <= 0 || fps > 120) throw new ArgumentOutOfRangeException(nameof(fps));
            Width = width; Height = height; Fps = fps; _quality = Math.Clamp(quality, 1, 99);
        }

        public int Width { get; }
        public int Height { get; }
        public int Fps { get; }
        public int Frames => _frames.Count;

        /// <summary>Frame times in whole ms for <paramref name="frames"/> frames at <paramref name="fps"/>: each the step
        /// between two rounded instants, so they add up to the clip's rounded length (15 fps: 67, 66, 67, ...).</summary>
        public static int[] FrameDurations(int frames, int fps)
        {
            var d = new int[Math.Max(0, frames)];
            for (int i = 0; i < d.Length; i++) d[i] = (int)(Math.Round((i + 1) * 1000.0 / fps) - Math.Round(i * 1000.0 / fps));
            return d;
        }

        /// <summary>The box (x, y, w, h) holding every pixel with alpha in straight RGBA <paramref name="rgba"/>, its
        /// corner moved onto even coordinates (WebP stores frame offsets halved); null when the frame is empty.</summary>
        public static (int X, int Y, int W, int H)? AlphaBox(ReadOnlySpan<byte> rgba, int width, int height)
        {
            int x0 = width, y0 = height, x1 = -1, y1 = -1;
            for (int y = 0; y < height; y++)
            {
                int row = y * width * 4;
                for (int x = 0; x < width; x++)
                {
                    if (rgba[row + x * 4 + 3] == 0) continue;
                    if (x < x0) x0 = x; if (x > x1) x1 = x;
                    if (y < y0) y0 = y; if (y > y1) y1 = y;
                }
            }
            if (x1 < 0) return null;
            x0 &= ~1; y0 &= ~1;
            return (x0, y0, x1 - x0 + 1, y1 - y0 + 1);
        }

        /// <summary>Adds the next frame: straight (not premultiplied) RGBA, rows top-down, the canvas size.</summary>
        public void AddFrame(byte[] rgba)
        {
            ArgumentNullException.ThrowIfNull(rgba);
            if (rgba.Length != Width * Height * 4) throw new ArgumentException($"a frame is {Width}x{Height} RGBA", nameof(rgba));
            var box = AlphaBox(rgba, Width, Height) ?? (0, 0, 1, 1);
            var info = new SKImageInfo(box.W, box.H, SKColorType.Rgba8888, SKAlphaType.Unpremul);
            byte[] still;
            using (var bitmap = new SKBitmap(info))
            {
                var pixels = bitmap.GetPixels();
                int stride = bitmap.RowBytes;
                for (int y = 0; y < box.H; y++)
                    Marshal.Copy(rgba, ((box.Y + y) * Width + box.X) * 4, pixels + y * stride, box.W * 4);
                using var pixmap = bitmap.PeekPixels();
                using var data = pixmap.Encode(new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossy, _quality))
                    ?? throw new InvalidDataException("SkiaSharp did not encode the frame");
                still = data.ToArray();
            }
            _frames.Add((box.X, box.Y, box.W, box.H, FrameChunks(still)));
        }

        /// <summary>The clip: an animated WebP of every frame added, looping.</summary>
        public byte[] Build()
        {
            if (_frames.Count == 0) throw new InvalidOperationException("a clip needs a frame");
            var durations = FrameDurations(_frames.Count, Fps);
            using var body = new MemoryStream();
            var vp8x = new byte[10];
            vp8x[0] = 0x10 | 0x02;   // alpha, animation
            WriteU24(vp8x, 4, Width - 1);
            WriteU24(vp8x, 7, Height - 1);
            WriteChunk(body, "VP8X", vp8x);
            WriteChunk(body, "ANIM", new byte[6]);   // background transparent, loop for ever
            for (int i = 0; i < _frames.Count; i++)
            {
                var (x, y, w, h, chunks) = _frames[i];
                var anmf = new byte[16 + chunks.Length];
                WriteU24(anmf, 0, x / 2);
                WriteU24(anmf, 3, y / 2);
                WriteU24(anmf, 6, w - 1);
                WriteU24(anmf, 9, h - 1);
                WriteU24(anmf, 12, durations[i]);
                anmf[15] = 0x02 | 0x01;   // do not blend, dispose to background
                Buffer.BlockCopy(chunks, 0, anmf, 16, chunks.Length);
                WriteChunk(body, "ANMF", anmf);
            }
            using var file = new MemoryStream((int)body.Length + 12);
            file.Write("RIFF"u8);
            Span<byte> size = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)(4 + body.Length));
            file.Write(size);
            file.Write("WEBP"u8);
            body.Position = 0;
            body.CopyTo(file);
            return file.ToArray();
        }

        /// <summary>The image chunks of a single-picture WebP (ALPH and VP8, or VP8L), with their headers and padding, as
        /// an ANMF frame carries them. Anything else (VP8X, ICCP, EXIF, XMP) is left out.</summary>
        internal static byte[] FrameChunks(byte[] still)
        {
            if (still.Length < 20 || !still.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !still.AsSpan(8, 4).SequenceEqual("WEBP"u8))
                throw new InvalidDataException("not a WebP picture");
            using var outp = new MemoryStream();
            int p = 12;
            bool image = false;
            while (p + 8 <= still.Length)
            {
                var tag = still.AsSpan(p, 4);
                long size = BinaryPrimitives.ReadUInt32LittleEndian(still.AsSpan(p + 4, 4));
                long whole = 8 + size + (size & 1);
                if (p + 8 + size > still.Length) throw new InvalidDataException("a WebP chunk runs past the end");
                if (tag.SequenceEqual("ALPH"u8) || tag.SequenceEqual("VP8 "u8) || tag.SequenceEqual("VP8L"u8))
                {
                    outp.Write(still, p, (int)Math.Min(whole, still.Length - p));
                    if (whole > still.Length - p) outp.WriteByte(0);
                    if (!tag.SequenceEqual("ALPH"u8)) image = true;
                }
                p += (int)whole;
            }
            if (!image) throw new InvalidDataException("a WebP picture without image data");
            return outp.ToArray();
        }

        private static void WriteChunk(Stream s, string tag, byte[] payload)
        {
            Span<byte> head = stackalloc byte[8];
            for (int i = 0; i < 4; i++) head[i] = (byte)tag[i];
            BinaryPrimitives.WriteUInt32LittleEndian(head[4..], (uint)payload.Length);
            s.Write(head);
            s.Write(payload);
            if ((payload.Length & 1) == 1) s.WriteByte(0);
        }

        private static void WriteU24(byte[] b, int at, int v)
        {
            b[at] = (byte)v; b[at + 1] = (byte)(v >> 8); b[at + 2] = (byte)(v >> 16);
        }
    }
}
