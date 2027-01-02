using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.ScreenCapture;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

// Use the actual model files copied by the Mac project. A package check can point
// CCP_TEST_MAC_APP at an extracted test bundle. Never fall back to loose models then.
[Collection(RunsAloneCollection.Name)]
public sealed class MacPackagedOcrTests
{
    private static string FontPath([CallerFilePath] string file = "") =>
        Path.Combine(Path.GetDirectoryName(file)!, "Fixtures", "ocr-test-noto-sans-sc.otf");

    private static string? BundleModels()
    {
        if (Environment.GetEnvironmentVariable("CCP_TEST_MAC_APP") is not { } path) return null;
        Assert.True(Path.IsPathFullyQualified(path));
        var app = new DirectoryInfo(path);
        Assert.True(app.Exists && app.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase));
        var contents = Path.Combine(app.FullName, "Contents");
        Assert.True(File.Exists(Path.Combine(contents, "Info.plist")));
        var executable = Path.Combine(contents, "MacOS");
        Assert.True(Directory.Exists(executable));
        var models = MacOcrModels.Folder(executable);
        Assert.Equal(Path.Combine(contents, "Resources", "models", "v5"), models);
        return models;
    }

    [Theory]
    [InlineData("en", "Good girl obey 2026")]
    [InlineData("zh", "服从命令")]
    public void ReadsGeneratedTextAndRejectsAnEmptyFrame(string language, string target)
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Mac OCR model delivery");
        Assert.True(SandboxNet.Active);
        using var engine = new RapidScreenOcrEngine(BundleModels(), () => ["en", language]);
        Assert.True(engine.IsAvailable, "Missing or unmaterialized Mac OCR models");

        const int width = 1920, height = 1080;
        const float x = 300, y = 400;
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        using var face = SKTypeface.FromFile(FontPath());
        Assert.NotNull(face);
        using var font = new SKFont(face, 48);
        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        ScreenFrame Card() => new("fixture", new Rectangle(0, 0, width, height), 1,
            width, height, bitmap.RowBytes, ScreenPixelFormat.Bgra32, bitmap.Bytes);

        canvas.Clear(SKColors.White);
        canvas.Flush();
        var token = TestContext.Current.CancellationToken;
        Assert.Empty(engine.Recognize(Card(), token)!);
        Assert.True(engine.IsAvailable, "Mac OCR initialization failed");

        canvas.DrawText(target, x, y, font, paint);
        canvas.Flush();
        var words = engine.Recognize(Card(), token);
        Assert.NotNull(words);
        if (language == "en") Assert.Equal(target.Split(' '), words.Select(w => w.Text));
        else Assert.Equal(target, string.Concat(words.Select(w => w.Text)).Replace(" ", ""));

        font.MeasureText(target, out var drawn);
        drawn.Offset(x, y);
        // The detector expands a line by up to half an em. Every centre still belongs on the text.
        var area = Rectangle.FromLTRB((int)drawn.Left - 24, (int)drawn.Top - 24,
            (int)drawn.Right + 24, (int)drawn.Bottom + 24);
        Assert.All(words, word =>
        {
            var box = word.Bounds;
            Assert.True(box.Width > 0 && box.Height > 0 && area.Contains(box));
            Assert.True(drawn.Contains(box.X + box.Width / 2f, box.Y + box.Height / 2f));
        });
    }
}
