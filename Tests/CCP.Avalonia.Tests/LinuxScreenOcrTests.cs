using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.ScreenCapture;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

// The Linux Screen OCR engine (RapidOcrNet, from #5288) and its scan path. The real-engine cases run on the models the
// Linux build copies into this test output; the Windows build ships no models (it reads through the WinRT helper).
public class LinuxScreenOcrTests(ITestOutputHelper output)
{
    private static readonly Lazy<RapidScreenOcrEngine> Engine = new(() => new RapidScreenOcrEngine(languages: () => ["en"]));
    private static readonly SKTypeface Face = SKTypeface.FromFile(Fixture()) ?? throw new FileNotFoundException("OCR test font");
    private static string Fixture([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "Fixtures", "ocr-test-noto-sans-sc.otf");

    private static void LinuxOnly() => Assert.SkipUnless(OperatingSystem.IsLinux(), "OCR models ship with the Linux build only");

    // White BGRA frame, text drawn black at (x, baseline) in the fixture font (a Noto Sans CJK subset, never a runner font).
    private static (byte[] Pixels, SKRect Drawn) Draw(string? text, int width = 1920, int height = 1080, float x = 300, float y = 400)
    {
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var bitmap = new SKBitmap(info);
        using var canvas = new SKCanvas(bitmap);
        using var font = new SKFont(Face, 48);
        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        canvas.Clear(SKColors.White);
        var drawn = SKRect.Empty;
        if (text != null) { canvas.DrawText(text, x, y, font, paint); font.MeasureText(text, out drawn); drawn.Offset(x, y); }
        canvas.Flush();
        return (bitmap.Bytes, drawn);
    }

    private static ScreenFrame Frame(string? text) =>
        new("test", new Rectangle(0, 0, 1920, 1080), 1, 1920, 1080, 1920 * 4, ScreenPixelFormat.Bgra32, Draw(text).Pixels);

    [Fact]
    public void DrawnWordsAreReadWithBoxesInsideTheDrawnArea()
    {
        LinuxOnly();
        var (pixels, drawn) = Draw("Good girl obey 2026");
        Assert.True(Engine.Value.IsAvailable);
        Engine.Value.Recognize(Frame(null), TestContext.Current.CancellationToken); // model load is not part of the per-frame cost
        var sw = Stopwatch.StartNew();
        var words = Engine.Value.Recognize(new ScreenFrame("test", new Rectangle(0, 0, 1920, 1080), 1, 1920, 1080, 1920 * 4, ScreenPixelFormat.Bgra32, pixels), TestContext.Current.CancellationToken)!;
        output.WriteLine($"{sw.ElapsedMilliseconds} ms: " + string.Join(" | ", words.Select(w => $"{w.Text} {w.Bounds}")));
        Assert.Equal(["Good", "girl", "obey", "2026"], words.Select(w => w.Text));
        // DBNet unclips its boxes beyond the glyphs, so allow half an em around the drawn text; the centre must be on it.
        var area = Rectangle.FromLTRB((int)drawn.Left - 24, (int)drawn.Top - 24, (int)drawn.Right + 24, (int)drawn.Bottom + 24);
        Assert.All(words, w => Assert.True(area.Contains(w.Bounds) &&
            drawn.Contains(w.Bounds.X + w.Bounds.Width / 2f, w.Bounds.Y + w.Bounds.Height / 2f), $"{w.Text} {w.Bounds} outside {drawn}"));
    }

    [Fact]
    public void BlankFrameHasNoWords()
    {
        LinuxOnly();
        Assert.Empty(Engine.Value.Recognize(Frame(null), TestContext.Current.CancellationToken)!);
    }

    // One engine across the cases, so each one also switches the loaded recognizers to its languages.
    private static string? _language;
    private static readonly Lazy<RapidScreenOcrEngine> ScriptEngine = new(() => new RapidScreenOcrEngine(languages: () => ["en", _language]));

    [Theory] // the Latin recognizer reads none of these; an English UI must not stop the OS language's script
    [InlineData("zh_CN.UTF-8", "服从命令")]
    [InlineData("ja-JP", "いい子だね")]
    [InlineData("ko", "착한 소녀")]
    [InlineData("ru", "Хорошая девочка")]
    [InlineData("ja", "Good girl obey")] // two recognizers read the line once
    public void EachLanguageReadsItsScriptBesideAnEnglishUi(string language, string text)
    {
        LinuxOnly();
        _language = language;
        var words = ScriptEngine.Value.Recognize(Frame(text), TestContext.Current.CancellationToken)!;
        output.WriteLine(string.Join(" | ", words.Select(w => $"{w.Text} {w.Bounds}")));
        Assert.Equal(text.Replace(" ", ""), string.Concat(words.Select(w => w.Text)).Replace(" ", ""));
    }

    [Fact]
    public void OsLanguagesPickLatinAndAtMostOneOtherScript()
    {
        var languages = RapidScreenOcrEngine.OsLanguages(n => n switch { "LANGUAGE" => "en_GB:ko:uk", "LANG" => "ja_JP.UTF-8", _ => null }).ToArray();
        Assert.Equal("en_GB|ko|uk|ja_JP.UTF-8", string.Join("|", languages[^5..^1]));
        Assert.Equal(["latin", "korean"], RapidScreenOcrEngine.RecognizerSet(languages).Select(r => r.Rec.Split('_')[0]));
        Assert.Equal(["latin"], RapidScreenOcrEngine.RecognizerSet(["en", "de-DE", null]).Select(r => r.Rec.Split('_')[0]));
    }

    [Fact]
    public void MissingModelsAreUnavailableWithoutThrowing()
    {
        using var engine = new RapidScreenOcrEngine(Path.Combine(Path.GetTempPath(), "ccp-no-ocr-models-" + Guid.NewGuid()), () => ["en"]);
        Assert.False(engine.IsAvailable);
        Assert.Empty(engine.Recognize(Frame("Good girl"), TestContext.Current.CancellationToken)!);
        Assert.Null(ScreenOcrService.CreateSource(new PortalScreenFrames(), engine));
    }

    [Fact]
    public void ShippedModelsAreInTheTestOutput()
    {
        LinuxOnly();
        foreach (var model in new[] { "ch_PP-OCRv5_mobile_det.onnx", "latin_PP-OCRv5_rec_mobile_infer.onnx", "ppocrv5_latin_dict.txt",
                     "ch_PP-OCRv5_rec_mobile.onnx", "korean_PP-OCRv5_rec_mobile.onnx", "eslav_PP-OCRv5_rec_mobile.onnx" })
            Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, "models", "v5", model)), model);
    }

    // A sandboxed run (every test) has no capture, so the production Linux source is never built and no test reads the real screen.
    [Fact]
    public void NoCaptureLeavesTheSourceNull()
    {
        Assert.True(ConditioningControlPanel.Services.SandboxNet.Active);
        Assert.Null(ScreenOcrService.CreateSource(null, new FakeEngine()));
        Assert.Null(ScreenOcrService.Linux.Value);
    }

    private sealed class FakeEngine : IScreenOcrEngine
    {
        public readonly List<string> Calls = [];
        public string Recognizers { get; set; } = "latin";
        public bool IsAvailable => true;
        public bool Fail;
        public IReadOnlyList<OcrWord>? Recognize(ScreenFrame frame, CancellationToken cancellationToken = default)
        {
            Calls.Add(frame.Screen);
            return Fail ? null : [new($"{frame.Screen}-{Calls.Count}", new Rectangle(1, 0, 1, 1))];
        }
        public void Dispose() { }
    }

    private static Task<IReadOnlyList<CaptureMonitor>> Monitors(params CaptureMonitor[] monitors) => Task.FromResult<IReadOnlyList<CaptureMonitor>>(monitors);

    [Fact]
    public async Task ScanReadsEveryMonitorAndMapsWordsToTheDesktop()
    {
        var source = new DesktopScreenFrames(m => new byte[m.Bounds.Width * m.Bounds.Height * 4],
            () => Monitors(new CaptureMonitor("left", new Rectangle(-2, 0, 2, 1), 1), new CaptureMonitor("right", new Rectangle(0, 0, 2, 1), 2)));
        var words = await ScreenOcrService.Scan(source, new FakeEngine())(TestContext.Current.CancellationToken);
        Assert.Equal([new ScreenOcrService.Word("left-1", new Rectangle(-1, 0, 1, 1), "left"),
            new ScreenOcrService.Word("right-2", new Rectangle(1, 0, 1, 1), "right")], words);
        Assert.Empty(await ScreenOcrService.Scan(new UnavailableScreenFrames(), new FakeEngine())(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task UnchangedMonitorsReuseTheirWordsUntilTheScannerStops()
    {
        byte left = 0;
        var source = new DesktopScreenFrames(m => { var px = new byte[m.Bounds.Width * m.Bounds.Height * 4]; if (m.Name == "left") px[0] = left; return px; },
            () => Monitors(new CaptureMonitor("left", new Rectangle(0, 0, 2, 1), 1), new CaptureMonitor("right", new Rectangle(2, 0, 2, 1), 1)));
        var engine = new FakeEngine();
        var scan = ScreenOcrService.Scan(source, engine);
        using CancellationTokenSource first = new(), second = new(); // one token per scanner run, as ScreenOcrService.Sync makes
        Assert.Equal(["left-1", "right-2"], (await scan(first.Token)).Select(w => w.Text));
        Assert.Equal(["left-1", "right-2"], (await scan(first.Token)).Select(w => w.Text)); // same words re-delivered
        left = 9; // only the left monitor changed
        Assert.Equal(["left-3", "right-2"], (await scan(first.Token)).Select(w => w.Text));
        await scan(second.Token);
        Assert.Equal(5, engine.Calls.Count); // a restarted scanner drops the cache: both monitors are read again
        engine.Recognizers = "latin|ch"; // a language change: unchanged monitors are read with the new recognizers
        Assert.Equal(["left-6", "right-7"], (await scan(second.Token)).Select(w => w.Text));
        (engine.Fail, left) = (true, 1); // a failed read delivers nothing and is read again next scan (WPF re-reads every scan)
        Assert.Equal(["right-7"], (await scan(second.Token)).Select(w => w.Text)); engine.Fail = false;
        Assert.Equal(["left-9", "right-7"], (await scan(second.Token)).Select(w => w.Text));
    }

    // Capture to keyword words end to end: a monitor at a negative origin, read by the real engine.
    [Fact]
    public async Task RealEngineWordsLandOnTheDesktopThroughTheScan()
    {
        LinuxOnly();
        var pixels = Draw("Good girl obey", 1280, 720, 100, 300).Pixels;
        var source = new DesktopScreenFrames(_ => pixels, () => Monitors(new CaptureMonitor("left", new Rectangle(-1280, 0, 1280, 720), 1)));
        var words = await ScreenOcrService.Scan(source, Engine.Value)(TestContext.Current.CancellationToken);
        var obey = Assert.Single(words, w => w.Text == "obey");
        Assert.Equal("left", obey.Screen);
        Assert.InRange(obey.Bounds.Left, -1280 + 100, -1280 + 1000);
    }
}
