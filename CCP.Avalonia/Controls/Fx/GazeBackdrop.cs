using System;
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
    private static readonly Color Card = Color.FromRgb(0x1B, 0x12, 0x30);   // of the panels in both windows
    private readonly Bitmap? _art = ModArt.TryLoad("bubble.png", 640);
    private RenderTargetBitmap? _drawn;                        // drawn once: the bubble moves over it, and all this light every time is a lot for a PC without a graphics card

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

    /// <summary>The mod's colour for the buttons and headings on the panels, lighter when it is too dark to read there.</summary>
    internal static Color Readable(Color c)
    {
        static double Of(byte b) => b / 255.0 is var v && v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4);
        static double Bright(Color c) => .2126 * Of(c.R) + .7152 * Of(c.G) + .0722 * Of(c.B);
        for (int i = 0; i <= 20; i++)
            if (Mix(c, Colors.White, i / 20.0) is var lighter && (Bright(lighter) + .05) / (Bright(Card) + .05) >= 4.5) return lighter;
        return Colors.White;
    }

    /// <summary>What both windows' panels take their colour from.</summary>
    internal static void Colour(Window window) => window.Resources["GazeAccentBrush"] = new ImmutableSolidColorBrush(Readable(AmbientFxCanvas.Env.GlowColor));

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _drawn?.Dispose();
        _drawn = null;
    }

    public override void Render(DrawingContext dc)
    {
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var size = new PixelSize(Math.Max(1, (int)Math.Ceiling(Bounds.Width * scale)), Math.Max(1, (int)Math.Ceiling(Bounds.Height * scale)));
        if (_drawn?.PixelSize != size)
        {
            _drawn?.Dispose();
            _drawn = new RenderTargetBitmap(size);             // at 96 dpi: with more, only a corner of it would be shown
            using var on = _drawn.CreateDrawingContext();
            Paint(on, size.Width, size.Height);
        }
        dc.DrawImage(_drawn, new Rect(_drawn.Size), new Rect(Bounds.Size));
    }

    private void Paint(DrawingContext dc, double w, double h)
    {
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
