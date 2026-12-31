using System;
using System.Collections.Generic;
using System.Text;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Views.Features;

// Each sign is drawn at twice its 120 x 100 design size, one bitmap per moving part.
// Hover moves the cached glass, so there is no blur or path parsing on a frame tick.
internal sealed partial class NeonTile
{
    private sealed record Tube(string Path, float Width = 8.6f, string? Accent = null, float Glass = 0);
    private sealed record Piece(string Name, Bitmap Image);
    private sealed record Design(string[] Light, List<(string Name, Tube[] Tubes)> Parts);
    private static readonly Dictionary<string, List<Piece>> Signs = new();

    private static string Coil()
    {
        var sb = new StringBuilder();
        for (int i = 0; i <= 144; i++)
        {
            double r = 1.4 + i * .26, a = .62 + (i - 144) * Math.PI / 30;
            sb.Append(i == 0 ? 'M' : 'L');
            sb.Append(FormattableString.Invariant($"{60 + r * Math.Cos(a):F1} {51 + r * Math.Sin(a):F1}"));
        }
        return sb.ToString();
    }

    private static List<Piece> Sign(string key)
    {
        if (Signs.TryGetValue(key, out var cached)) return cached;
        var parts = new List<Piece>();
        if (DashboardDesign(key) is { } design)
            foreach (var (name, tubes) in design.Parts) parts.Add(new(name, Paint(design.Light, tubes)));
        return Signs[key] = parts;
    }

    private static Design? DashboardDesign(string key)
    {
        string[] light = [];
        var parts = new List<(string, Tube[])>();
        void Light(string a, string b, string c) => light = [a, b, c];
        void Part(string name, params Tube[] tubes) => parts.Add((name, tubes));

        switch (key)
        {
            case "pop":
                Light("#38faff", "#009bff", "#ec77ff");
                Part("soapBig", new Tube("M69 58a26 26 0 1 1-52 0 26 26 0 1 1 52 0Z", Glass: .115f),
                    new Tube("M28 54q2-9 12-12 M51 74q4-2 7-6", 4.6f, "#a5ffff"));
                Part("soapTop", new Tube("M102 28a16 16 0 1 1-32 0 16 16 0 1 1 32 0Z", 7.9f, Glass: .115f),
                    new Tube("M80 27q1-4 6-5", 3.8f, "#bdfaff"));
                Part("soapTiny", new Tube("M100 72a10 10 0 1 1-20 0 10 10 0 1 1 20 0Z", 7f, Glass: .115f));
                Part("twinkle", new Tube("M34 9Q34 17 26 17Q34 17 34 25Q34 17 42 17Q34 17 34 9Z", 4f, "#67fbff"));
                break;
            case "flash":
                Light("#ffd051", "#ff730b", "#ff4339");
                Part("backPhoto", new Tube("M19 63 13 27Q12 21 18 20L63 12Q67 11 68 15", 7.8f));
                Part("photo", new Tube("M39 26 94 33Q100 34 99 40L94 79Q93 86 87 85L32 78Q26 77 27 71L32 32Q33 25 39 26Z", Glass: .115f),
                    new Tube("M39 61 48 53 57 62 74 48 86 66 M56 42a4 4 0 1 1-8 0 4 4 0 1 1 8 0Z", 6.2f, "#ffb81b"),
                    new Tube("M38 69 83 74", 3.8f, "#ffdf67"));
                Part("rays", new Tube("M86 19 89 11 M98 23 105 18", 5f, "#ffcf55"));
                break;
            case "spiral":
                Light("#df64ff", "#822cff", "#ba69ff");
                Part("coil", new Tube(Coil(), 8.9f));
                Part("twinkle", new Tube("M22 18v12 M16 24h12 M99 70v12 M93 76h12", 5.9f, "#f481ff"),
                    new Tube("M98 23h.1 M21 77h.1", 5.2f, "#ebb5ff"));
                break;
            case "bounce":
                Light("#fff06e", "#ffc112", "#ff7806");
                Part("corners", new Tube("M12 30V19q0-5 5-5h11 M92 14h11q5 0 5 5v11 M108 70v11q0 5-5 5H92 M28 86H17q-5 0-5-5V70", 5.7f, "#ff991f"));
                Part("badge", new Tube("M30 33H38C53 33 49 53 34 53H26L30 33 M52 33 58 54 74 33 M80 33H88C103 33 99 53 84 53H76L80 33", 7.2f),
                    new Tube("M29 66C44 60 77 60 91 66C77 72 44 72 29 66Z", 4.8f, "#ffba13", .28f));
                break;
            case "lock":
                Light("#ff6a6d", "#ff364c", "#ff226e");
                Part("hasp", new Tube("M41 39V30a19 19 0 0 1 38 0v9", 8.9f));
                Part("case", new Tube("M38 39H82Q92 39 92 49V76Q92 86 82 86H38Q28 86 28 76V49Q28 39 38 39Z", Glass: .115f),
                    new Tube("M67 58a7 7 0 1 1-14 0 7 7 0 1 1 14 0Z M60 65v9", 6.6f, "#ffb172"));
                Part("rays", new Tube("M26 28 19 21 M18 41l-7-2 M94 28l7-7 M102 41l7-2", 4.5f, "#ff786c"));
                break;
            case "pink":
                Light("#ff8bdf", "#ff25aa", "#ff43dc");
                Part("monitor", new Tube("M24 15H96Q104 15 104 23V62Q104 70 96 70H24Q16 70 16 62V23Q16 15 24 15Z M60 71V85 M42 85H78", Glass: .115f));
                Part("heart", new Tube("M60 58C55 54 42 46 42 37C42 27 54 24 60 33C66 24 78 27 78 37C78 46 65 54 60 58Z", 7.3f, "#ff61b8", .22f));
                Part("shine", new Tube("M27 36 34 27 M87 59 94 51", 4.4f, "#ff8bdf"));
                break;
            case "video":
                Light("#89ffce", "#1de9a9", "#01afa7");
                Part("clap", new Tube("M21 42 18 31Q17 26 22 25L88 11Q93 10 94 15L96 25 21 42Z M35 23 47 35 M58 18 70 30 M80 13 92 25", 7.2f, Glass: .115f));
                Part("frame", new Tube("M21 42H99V76Q99 84 91 84H29Q21 84 21 76V42Z", Glass: .115f));
                Part("play", new Tube("M53 53 71 63 53 73Z", 6.9f, "#bbff7f", .36f));
                break;
            case "count":
                Light("#62f5ff", "#00b2f6", "#557cff");
                Part("counter", new Tube("M87 52a35 35 0 1 1-70 0 35 35 0 1 1 70 0Z", Glass: .115f),
                    new Tube("M25 42q3-10 12-15", 4.5f, "#62f5ff"));
                Part("digits", new Tube("M48 35 42 69 M62 35 56 69 M37 46H69 M35 58H67", 6.8f, "#7affdd"));
                Part("soapTiny", new Tube("M103 18a8 8 0 1 1-16 0 8 8 0 1 1 16 0Z", 7.2f, Glass: .115f));
                break;
            case "sub":
                Light("#ccff48", "#68ed4b", "#09e69f");
                Part("speech", new Tube("M35 17H90Q103 17 103 30V56Q103 69 90 69H61L40 86V69H35Q22 69 22 56V30Q22 17 35 17Z", Glass: .115f));
                Part("quote1", new Tube("M45 37H53V45L47 51", 7.6f, "#efff73"));
                Part("quote2", new Tube("M70 37H78V45L72 51", 7.6f, "#efff73"));
                Part("rays", new Tube("M10 31H13 M7 43H13 M10 55H13", 4.3f, "#ccff48"));
                break;
            case "wipe":
                Light("#79c9ff", "#347bff", "#7353ff");
                Part("windshield", new Tube("M22 22Q60 10 98 22Q101 23 102 28L111 72Q113 80 105 80Q60 76 15 80Q7 80 9 72L18 28Q19 23 22 22Z", 8.1f, Glass: .115f));
                Part("gleam", new Tube("M64 37L70 29 M77 38L81 33", 4.3f, "#84bcff"));
                Part("leftArm", new Tube("M49 85L37 56", 6.4f, "#97a9ff"),
                    new Tube("M24 43L49 66", 8.4f, "#20f4ff"));
                Part("rightArm", new Tube("M91 85L79 56", 6.4f, "#97a9ff"),
                    new Tube("M66 43L91 66", 8.4f, "#20f4ff"));
                break;
            case "drain":
                Light("#ffa0f6", "#ff43b3", "#9e41ff");
                Part("brain", new Tube("M24 60C10 57 11 37 22 33C22 23 31 16 42 18C49 7 68 7 75 17C86 13 99 24 97 35C111 42 106 60 94 62C91 73 79 74 73 67Q70 64 65 64H52Q47 64 45 71C42 82 30 80 30 69Q30 62 24 60Z", 8.3f, Glass: .115f),
                    new Tube("M42 18Q38 27 48 32 M22 33Q35 33 35 43 M75 17Q79 28 68 32Q60 35 62 43 M97 35Q83 33 82 44 M43 61Q41 48 53 48 M74 66Q68 53 81 53", 6.5f, "#ff78ea"));
                Part("drop", new Tube("M59 73C57 77 52 82 52 85A7 7 0 0 0 66 85C66 82 61 77 59 73Z", 5.9f, "#be6cff", .65f));
                break;
        }
        return parts.Count == 0 ? null : new Design(light, parts);
    }

    private static Bitmap Paint(string[] light, Tube[] tubes, int scale = 2)
    {
        using var bitmap = new SKBitmap(140 * scale, 120 * scale, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        canvas.Scale(scale);
        canvas.Translate(10, 10);
        Ink(canvas, light, tubes);
        return Freeze(bitmap);
    }

    private static void Ink(SKCanvas canvas, string[] light, Tube[] tubes)
    {
        var colors = Array.ConvertAll(light, SKColor.Parse);
        using var gradient = SKShader.CreateLinearGradient(new SKPoint(20, 12), new SKPoint(53, 91),
            colors, new[] { 0f, .58f, 1f }, SKShaderTileMode.Clamp);
        using var halo = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 3.1f);
        using var ink = new SKPaint { IsAntialias = true, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        foreach (var t in tubes)
        {
            using var path = SKPath.ParseSvgPathData(t.Path);
            var color = t.Accent is null ? SKColors.White : SKColor.Parse(t.Accent);
            ink.Shader = t.Accent is null ? gradient : null;
            if (t.Glass > 0)
            {
                ink.Style = SKPaintStyle.Fill;
                ink.Color = color.WithAlpha((byte)(255 * t.Glass));
                canvas.DrawPath(path, ink);
            }
            ink.Style = SKPaintStyle.Stroke;
            ink.MaskFilter = halo;
            ink.Color = color.WithAlpha(158);
            ink.StrokeWidth = t.Width * 1.34f;
            canvas.DrawPath(path, ink);
            ink.MaskFilter = null;
            ink.Color = color;
            ink.StrokeWidth = t.Width;
            canvas.DrawPath(path, ink);
            ink.Shader = null;
            ink.Color = new SKColor(255, 252, 255, 240);
            ink.StrokeWidth = t.Width * .425f;
            canvas.DrawPath(path, ink);
        }
    }

    private static Bitmap Freeze(SKBitmap bitmap) => new(PixelFormat.Bgra8888, AlphaFormat.Premul, bitmap.GetPixels(),
        new PixelSize(bitmap.Width, bitmap.Height), new Vector(96, 96), bitmap.RowBytes);
}
