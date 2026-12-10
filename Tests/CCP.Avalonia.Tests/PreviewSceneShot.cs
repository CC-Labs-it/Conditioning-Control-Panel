using System;
using System.IO;
using ConditioningControlPanel.Controls.Preview;
using SkiaSharp;

namespace CCP.Avalonia.Tests;

/// <summary>
/// A headless still of one Live Preview scene for the scene lanes (lane P2, 2026-12-09): the mock desktop
/// (<see cref="PreviewDesktop.Paint"/>) with the scene drawn over it, in screen DIPs at a fixed scale, the
/// way the host lays them (bezel and host chrome left out: that is the host's, lane R0). No window, no
/// Avalonia visual tree, no sound. With env CCP_ROWS_DUMP=&lt;dir&gt; a still is saved there as a PNG.
/// </summary>
internal static class PreviewSceneShot
{
    public static readonly SKRect Screen = new(0, 0, 378, 1078);
    public const float Scale = 1.5f;

    /// <summary>The desktop alone, or the desktop with <paramref name="scene"/> over it.</summary>
    public static SKBitmap Shot(IPreviewScene? scene, SKRect? screen = null)
    {
        var s = screen ?? Screen;
        int w = (int)Math.Ceiling(s.Width * Scale), h = (int)Math.Ceiling(s.Height * Scale);
        var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var c = new SKCanvas(bmp);
        c.Clear(SKColors.Black);
        c.Scale(Scale);
        c.Translate(-s.Left, -s.Top);
        c.Save();
        c.ClipRect(s);
        if (scene is IPreviewWallpaperScene)
        {
            scene.Render(c, s, s);
            PreviewDesktop.Paint(c, s.Width, s.Height, wallpaper: false);
        }
        else
        {
            PreviewDesktop.Paint(c, s.Width, s.Height);
            scene?.Render(c, s, s);
        }
        c.Restore();
        c.Flush();
        return bmp;
    }

    /// <summary>The pixel under a point given in screen DIPs.</summary>
    public static SKColor At(SKBitmap shot, SKPoint dip)
        => shot.GetPixel(Math.Clamp((int)(dip.X * Scale), 0, shot.Width - 1), Math.Clamp((int)(dip.Y * Scale), 0, shot.Height - 1));

    /// <summary>Saves the still as <c>&lt;name&gt;.png</c> when CCP_ROWS_DUMP names a folder.</summary>
    public static void Dump(SKBitmap shot, string name)
    {
        var dir = Environment.GetEnvironmentVariable("CCP_ROWS_DUMP");
        if (dir is not { Length: > 0 }) return;
        Directory.CreateDirectory(dir);
        using var img = SKImage.FromBitmap(shot);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        using var fs = File.Create(Path.Combine(dir, name + ".png"));
        data.SaveTo(fs);
    }

    /// <summary>How many of a coarse grid of pixels differ between two stills of the same size.</summary>
    public static int Differs(SKBitmap a, SKBitmap b, int step = 6)
    {
        int n = 0;
        for (int y = 0; y < a.Height; y += step)
            for (int x = 0; x < a.Width; x += step)
                if (a.GetPixel(x, y) != b.GetPixel(x, y)) n++;
        return n;
    }

    public static void Run(IPreviewScene scene, double seconds)
    {
        for (double t = 0; t < seconds; t += 1 / 30.0) scene.Tick(1 / 30.0);
    }

    public static int RunFrames(PreviewDriver d, Action<double> advance, double seconds)
    {
        int moved = 0;
        for (double t = 0; t < seconds; t += 1 / 30.0)
        {
            advance(1 / 30.0);
            if (d.WantsClock && d.Frame()) moved++;
        }
        return moved;
    }

    /// <summary>The page's scene id finds the class by name with a public constructor without arguments.</summary>
    public static IPreviewScene ByName(string id)
    {
        var ns = typeof(ConditioningControlPanel.Controls.Preview.Scenes.LockCardPreviewScene).Namespace;
        var type = typeof(ConditioningControlPanel.Controls.Preview.Scenes.LockCardPreviewScene).Assembly
            .GetType(ns + "." + id + "PreviewScene", throwOnError: false, ignoreCase: true);
        if (type == null) throw new InvalidOperationException("no scene class for " + id);
        if (type.GetConstructor(Type.EmptyTypes) == null) throw new InvalidOperationException(type.Name + " has no public constructor without arguments");
        return (IPreviewScene)Activator.CreateInstance(type)!;
    }
}
