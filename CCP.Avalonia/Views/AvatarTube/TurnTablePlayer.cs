// The turntable (owner 2026-12-15, "i wanna be able to rotate the avatar in the tube like i do in the dressing room"): her
// rest pose baked turned a full circle in even steps (Assets/web/dressing/bake, clip "turn"), scrubbed under the player's
// drag instead of played. Every frame is decoded ahead, off the UI thread, with its glow and hit cells baked too, so a fast
// drag only copies pixels that are already there. Each frame keeps only its own opaque box (she fills a third of the
// canvas), so 72 frames hold about 29 MB while she is ready to turn; the tube lets go of them when she has not been turned
// or hovered for a while (AvatarTubeWindow.Turn.cs).
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Views.AvatarTube;

internal sealed class TurnTablePlayer : IDisposable
{
    /// <summary>One decoded frame: its opaque box on the canvas and that box's premultiplied BGRA rows.</summary>
    internal readonly record struct Frame(PixelRect Box, byte[] Pixels, AvatarGlowCells? Glow);

    /// <summary>Every frame of a turn clip, decoded.</summary>
    internal sealed class Decoded
    {
        public int Width, Height;
        public Frame[] Frames = Array.Empty<Frame>();
        public long Bytes;
        public double DecodeMs;
    }

    private readonly Image _target;
    private readonly Decoded _d;
    private WriteableBitmap? _bitmap;
    private int _index = -1;
    private PixelRect _shownBox;

    private TurnTablePlayer(Image target, Decoded d) { _target = target; _d = d; }

    public int FrameCount => _d.Frames.Length;
    public int FrameIndex => _index;
    public long Bytes => _d.Bytes;
    public double DecodeMs => _d.DecodeMs;
    internal int Copies { get; private set; }

    /// <summary>Decodes <paramref name="source"/> (her pack, a file or an asset) off the UI thread. Null when it is not a
    /// clip of at least two frames. The glow is baked for <paramref name="target"/>'s layout now.</summary>
    public static async Task<TurnTablePlayer?> LoadAsync(Image target, Uri source)
    {
        byte[] bytes;
        using (var stream = Helpers.Avatar3dShipped.OpenMedia(source))
        using (var memory = new MemoryStream()) { stream.CopyTo(memory); bytes = memory.ToArray(); }
        // AvatarGlow.LayoutScale's reading of the layer, taken here on the UI thread (the layer is hidden until a turn)
        double bw = target.Bounds.Width, bh = target.Bounds.Height;
        if (!(bw > 0 && bh > 0)) { bw = target.MaxWidth; bh = target.MaxHeight; }
        Func<int, int, double>? glowScale = target is not AvatarGlowImage ? null
            : (w, h) => bw > 0 && bh > 0 && !double.IsInfinity(bw) && !double.IsInfinity(bh) ? Math.Min(bw / w, bh / h) : 1;
        var d = await Task.Run(() => Decode(bytes, glowScale));
        return d == null ? null : new TurnTablePlayer(target, d);
    }

    /// <summary>Every frame of an animated image, cropped to its own opaque box, with its glow when
    /// <paramref name="glowScale"/> is given (the layer's DIP per pixel for a frame size). Null when not decodable.</summary>
    internal static Decoded? Decode(byte[] bytes, Func<int, int, double>? glowScale)
    {
        var watch = Stopwatch.StartNew();
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        if (codec == null || codec.FrameCount < 2) return null;
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKBitmap(info);
        var frames = new Frame[codec.FrameCount];
        var meta = codec.FrameInfo;
        int stride = canvas.RowBytes;
        long total = 0;
        double scale = glowScale?.Invoke(info.Width, info.Height) ?? 0;
        for (int i = 0; i < frames.Length; i++)
        {
            int req = i < meta.Length ? meta[i].RequiredFrame : -1;
            int prior = req >= 0 && req == i - 1 ? req : -1;
            if (req < 0) canvas.Erase(SKColors.Transparent);
            var r = codec.GetPixels(info, canvas.GetPixels(), new SKCodecOptions(i, prior));
            if (r != SKCodecResult.Success && r != SKCodecResult.IncompleteInput) return null;
            var span = canvas.GetPixelSpan();
            var box = OpaqueBox(span, info.Width, info.Height, stride);
            var pixels = new byte[box.Width * box.Height * 4];
            for (int y = 0; y < box.Height; y++)
                span.Slice((box.Y + y) * stride + box.X * 4, box.Width * 4).CopyTo(pixels.AsSpan(y * box.Width * 4));
            AvatarGlowCells? cells = glowScale == null ? null
                : AvatarGlow.Bake(span, info.Width, info.Height, stride, scale, AvatarGlow.AnimatedBlurRadius, AvatarGlow.AnimatedOpacity);
            frames[i] = new Frame(box, pixels, cells);
            total += pixels.Length;
        }
        return new Decoded { Width = info.Width, Height = info.Height, Frames = frames, Bytes = total, DecodeMs = watch.Elapsed.TotalMilliseconds };
    }

    /// <summary>The box of every pixel with any alpha (an empty frame keeps one pixel).</summary>
    internal static PixelRect OpaqueBox(ReadOnlySpan<byte> bgra, int w, int h, int stride)
    {
        int x0 = w, y0 = h, x1 = -1, y1 = -1;
        for (int y = 0; y < h; y++)
        {
            var row = bgra.Slice(y * stride, w * 4);
            int first = -1, last = -1;
            for (int x = 0; x < w; x++) if (row[x * 4 + 3] != 0) { first = x; break; }
            if (first < 0) continue;
            for (int x = w - 1; x >= first; x--) if (row[x * 4 + 3] != 0) { last = x; break; }
            if (y < y0) y0 = y;
            y1 = y;
            if (first < x0) x0 = first;
            if (last > x1) x1 = last;
        }
        return x1 < 0 ? new PixelRect(0, 0, 1, 1) : new PixelRect(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
    }

    /// <summary>Puts frame <paramref name="frame"/> (taken round the circle) on the layer. A frame already shown is not
    /// copied again.</summary>
    public void Show(int frame)
    {
        int n = _d.Frames.Length;
        if (n == 0) return;
        frame = ((frame % n) + n) % n;
        bool fresh = _bitmap == null;
        _bitmap ??= new WriteableBitmap(new PixelSize(_d.Width, _d.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        if (frame != _index || fresh)
        {
            var f = _d.Frames[frame];
            using (var fb = _bitmap.Lock())
            {
                if (fresh) Clear(fb.Address, fb.RowBytes, new PixelRect(0, 0, _d.Width, _d.Height));
                else Clear(fb.Address, fb.RowBytes, _shownBox);
                for (int y = 0; y < f.Box.Height; y++)
                    Marshal.Copy(f.Pixels, y * f.Box.Width * 4, fb.Address + (f.Box.Y + y) * fb.RowBytes + f.Box.X * 4, f.Box.Width * 4);
            }
            _shownBox = f.Box;
            _index = frame;
            Copies++;
            if (_target is AvatarGlowImage glow && f.Glow != null) glow.ShowGlow(f.Glow);
        }
        if (!ReferenceEquals(_target.Source, _bitmap)) _target.Source = _bitmap;
        _target.InvalidateVisual();
    }

    private byte[]? _zeros;

    private void Clear(IntPtr address, int rowBytes, PixelRect box)
    {
        if (_zeros == null || _zeros.Length < box.Width * 4) _zeros = new byte[_d.Width * 4];
        for (int y = 0; y < box.Height; y++)
            Marshal.Copy(_zeros, 0, address + (box.Y + y) * rowBytes + box.X * 4, box.Width * 4);
    }

    /// <summary>Takes the frame off the layer (the decoded frames stay for the next turn).</summary>
    public void Hide()
    {
        if (_bitmap != null && ReferenceEquals(_target.Source, _bitmap)) { _target.Source = null; (_target as AvatarGlowImage)?.ReleaseGlow(); }
        _bitmap?.Dispose(); _bitmap = null; _index = -1;
    }

    public void Dispose() => Hide();
}
