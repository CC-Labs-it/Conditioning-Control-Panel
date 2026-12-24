using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using ConditioningControlPanel.Avalonia.Helpers;

namespace ConditioningControlPanel.Avalonia.Controls.Fx;

/// <summary>What is behind the bubbles of both calibrations: a dark room in the mod's colour with a few big faint bubbles.
/// Nothing in it moves or stands out, because the eyes would go there instead of to the bubble.</summary>
internal sealed class GazeBackdrop : Control
{
    // Where they are and how wide, as shares of the window; they are cut off by its edges.
    private static readonly (double X, double Y, double Wide, double Seen)[] Far = { (.02, .86, .34, .13), (.99, .20, .27, .11), (.80, 1.02, .16, .08), (.20, -.03, .13, .07) };
    private readonly Bitmap? _art = ModArt.TryLoad("bubble.png", 640);

    public GazeBackdrop()
    {
        IsHitTestVisible = false;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
    }

    private static Color Mix(Color a, Color b, double share) => Color.FromRgb((byte)(a.R + (b.R - a.R) * share), (byte)(a.G + (b.G - a.G) * share), (byte)(a.B + (b.B - a.B) * share));

    /// <summary>A round light that fades out towards its edge.</summary>
    internal static IBrush Light(Color c, double strength) => new ImmutableRadialGradientBrush(new[]
    {
        new ImmutableGradientStop(0, new Color((byte)(255 * strength), c.R, c.G, c.B)), new ImmutableGradientStop(.35, new Color((byte)(255 * strength * .55), c.R, c.G, c.B)),
        new ImmutableGradientStop(.7, new Color((byte)(255 * strength * .15), c.R, c.G, c.B)), new ImmutableGradientStop(1, new Color(0, c.R, c.G, c.B)),
    }, radiusX: RelativeScalar.Middle, radiusY: RelativeScalar.Middle);

    public override void Render(DrawingContext dc)
    {
        var (w, h) = (Bounds.Width, Bounds.Height);
        var glow = AmbientFxCanvas.Env.GlowColor;
        dc.FillRectangle(new ImmutableSolidColorBrush(Mix(Color.FromRgb(11, 7, 20), glow, .03)), new Rect(0, 0, w, h));
        using var _ = dc.PushClip(new Rect(0, 0, w, h));
        dc.DrawEllipse(Light(Mix(Color.FromRgb(70, 40, 130), glow, .35), .42), null, new Point(w * .5, h * .5), w * .62, h * .85);
        dc.DrawEllipse(Light(glow, .16), null, new Point(w * .95, h * .05), w * .45, w * .45);
        dc.DrawEllipse(Light(Color.FromRgb(110, 80, 255), .16), null, new Point(w * .05, h * .95), w * .45, w * .45);
        if (_art == null) return;
        foreach (var (x, y, wide, seen) in Far)
            using (dc.PushOpacity(seen)) dc.DrawImage(_art, new Rect((x - wide / 2) * w, y * h - wide / 2 * w, wide * w, wide * w));
    }
}
