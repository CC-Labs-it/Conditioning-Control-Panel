using System.IO;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using ConditioningControlPanel.Services;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Helpers
{
    /// <summary>Avalonia's decoders ignore EXIF orientation; this turns their result upright (Core ImageOrientation).</summary>
    internal static class UprightBitmap
    {
        /// <summary>The upright picture. Disposes <paramref name="stored"/> when it returns a new bitmap.</summary>
        internal static Bitmap From(Bitmap stored, SKEncodedOrigin origin)
        {
            if (origin == SKEncodedOrigin.TopLeft) return stored;
            using (stored)
            {
                var size = stored.PixelSize;
                var pixels = new SKBitmap(new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
                using (var copy = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul))
                using (var frame = copy.Lock())
                {
                    stored.CopyPixels(frame);   // transcodes to Bgra8888 Premul
                    using var view = new SKBitmap();
                    view.InstallPixels(pixels.Info, frame.Address, frame.RowBytes);
                    using var canvas = new SKCanvas(pixels);
                    canvas.Clear(SKColors.Transparent);
                    canvas.DrawBitmap(view, 0, 0);
                }
                using var upright = ImageOrientation.Upright(pixels, origin);
                return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, upright.GetPixels(),
                    new PixelSize(upright.Width, upright.Height), new Vector(96, 96), upright.RowBytes);
            }
        }

        private static SKEncodedOrigin ReadOrigin(Stream stream)
        {
            var origin = SKEncodedOrigin.TopLeft;
            using (var view = new SKManagedStream(stream, disposeManagedStream: false))
            using (var codec = SKCodec.Create(view))
                if (codec != null) origin = codec.EncodedOrigin;
            stream.Position = 0;
            return origin;
        }

        internal static Bitmap Decode(Stream stream)
        {
            var origin = ReadOrigin(stream);
            return From(new Bitmap(stream), origin);
        }

        /// <summary>Upright picture <paramref name="width"/> pixels wide from a seekable stream.</summary>
        internal static Bitmap DecodeToWidth(Stream stream, int width)
        {
            var origin = ReadOrigin(stream);
            return From(ImageOrientation.SwapsAxes(origin) ? Bitmap.DecodeToHeight(stream, width) : Bitmap.DecodeToWidth(stream, width), origin);
        }
    }
}
