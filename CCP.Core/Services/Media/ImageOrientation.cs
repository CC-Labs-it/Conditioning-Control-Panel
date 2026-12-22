using SkiaSharp;

namespace ConditioningControlPanel.Services
{
    /// <summary>The EXIF orientation of a photo. Skia decodes the stored pixels and leaves turning them to the caller.</summary>
    internal static class ImageOrientation
    {
        /// <summary>Orientations 5 to 8: the upright picture has the stored width and height swapped.</summary>
        internal static bool SwapsAxes(SKEncodedOrigin origin) => origin is SKEncodedOrigin.LeftTop
            or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;

        /// <summary>Turns stored pixels upright; <paramref name="w"/> and <paramref name="h"/> are the upright size.</summary>
        internal static void ApplyTransform(SKCanvas canvas, SKEncodedOrigin origin, float w, float h)
        {
            switch (origin)
            {
                case SKEncodedOrigin.TopRight:
                    canvas.Scale(-1, 1, w * 0.5f, h * 0.5f);
                    break;
                case SKEncodedOrigin.BottomRight:
                    canvas.RotateDegrees(180, w * 0.5f, h * 0.5f);
                    break;
                case SKEncodedOrigin.BottomLeft:
                    canvas.Scale(1, -1, w * 0.5f, h * 0.5f);
                    break;
                case SKEncodedOrigin.LeftTop:
                    canvas.Scale(-1, 1);
                    canvas.RotateDegrees(90);
                    break;
                case SKEncodedOrigin.RightTop:
                    canvas.Translate(w, 0);
                    canvas.RotateDegrees(90);
                    break;
                case SKEncodedOrigin.RightBottom:
                    canvas.Translate(w, h);
                    canvas.Scale(-1, 1);
                    canvas.RotateDegrees(270);
                    break;
                case SKEncodedOrigin.LeftBottom:
                    canvas.Translate(0, h);
                    canvas.RotateDegrees(270);
                    break;
            }
        }

        /// <summary>The picture upright. Disposes <paramref name="stored"/> when it returns a new bitmap.</summary>
        internal static SKBitmap Upright(SKBitmap stored, SKEncodedOrigin origin)
        {
            if (origin == SKEncodedOrigin.TopLeft) return stored;
            using (stored)
            {
                var swap = SwapsAxes(origin);
                var upright = new SKBitmap(stored.Info.WithSize(swap ? stored.Height : stored.Width, swap ? stored.Width : stored.Height));
                using var canvas = new SKCanvas(upright);
                canvas.Clear(SKColors.Transparent);
                ApplyTransform(canvas, origin, upright.Width, upright.Height);
                canvas.DrawBitmap(stored, 0, 0);
                return upright;
            }
        }
    }
}
