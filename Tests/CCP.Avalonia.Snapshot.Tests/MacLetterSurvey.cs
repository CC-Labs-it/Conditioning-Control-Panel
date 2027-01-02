using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Platform;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia;
using ConditioningControlPanel.Avalonia.Platform;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Snapshot.Tests;

public sealed class MacLetterSurvey
{
    [Fact]
    public Task RecordSingleGlyphCoverage() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            Program.BuildAvaloniaApp()
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .With(AppFonts.Options(systemEmoji: false))
                .SetupWithoutStarting();
        var report = new List<string>();
        foreach (var (name, size) in new[] { ("Regular", 12), ("Semibold", 20) })
        {
            using var stream = AssetLoader.Open(new Uri($"avares://CCP.Avalonia/Resources/fonts/ccpsans/CCPSans-{name}.ttf"));
            using var data = new MemoryStream();
            stream.CopyTo(data);
            var bytes = data.ToArray();
            report.Add($"LETTER {name} {size} {bytes.Length} {Convert.ToHexString(SHA256.HashData(bytes))}");
            using var face = SKTypeface.FromStream(new MemoryStream(bytes, writable: false));
            Assert.NotNull(face);
            using var paint = new SKPaint { Color = SKColors.White, IsAntialias = true };
            using var font = new SKFont(face, size) { Edging = SKFontEdging.Antialias };
            foreach (var letter in new[] { "H", "M", "o" })
            {
                var glyph = face.GetGlyph(letter[0]);
                Assert.NotEqual((ushort)0, glyph);
                using var outline = font.GetGlyphPath(glyph);
                Assert.NotNull(outline);
                foreach (var mode in new[] { "direct", "outline", "shape" })
                {
                    using var bmp = new SKBitmap(48, 48, SKColorType.Rgba8888, SKAlphaType.Premul);
                    using var canvas = new SKCanvas(bmp);
                    canvas.Clear(SKColors.Transparent);
                    if (mode == "direct") canvas.DrawText(letter, 6, 32, SKTextAlign.Left, font, paint);
                    if (mode == "outline")
                    {
                        canvas.Translate(6, 32);
                        canvas.DrawPath(outline, paint);
                    }
                    if (mode == "shape") canvas.DrawCircle(18.5f, 20, 7.5f, paint);
                    canvas.Flush();
                    var alpha = bmp.Pixels.Select(c => c.Alpha).ToArray();
                    var nonzero = Enumerable.Range(0, alpha.Length).Where(i => alpha[i] != 0).ToArray();
                    Assert.NotEmpty(nonzero);
                    int left = nonzero.Min(i => i % 48), right = nonzero.Max(i => i % 48);
                    int top = nonzero.Min(i => i / 48), bottom = nonzero.Max(i => i / 48);
                    string hash = Convert.ToHexString(SHA256.HashData(alpha));
                    report.Add($"LETTER {name} {letter} {glyph} {mode} {left},{top},{right},{bottom} {nonzero.Length} {alpha.Count(i => i is > 0 and < 255)} {alpha.Sum(i => (int)i)} {hash}");
                }
            }
        }
        File.WriteAllLines(Environment.GetEnvironmentVariable("CCP_LAYOUT_REPORT")!, report);
        return Task.CompletedTask;
    });
}
