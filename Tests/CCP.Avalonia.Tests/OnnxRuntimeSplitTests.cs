using System;
using System.Drawing;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.ScreenCapture;
using Xunit;

namespace CCP.Avalonia.Tests;

// Linux ships two ONNX Runtimes (CCP.Avalonia.csproj): OCR's 1.32.0 in the app folder, sherpa-onnx's own 1.24.4 in
// runtimes/linux-x64/native/sherpa/. One shared copy fails one of them ("version `VERS_1.24.4' not found").
// HeadlessSmoke checks the other load order in the published app.
public class OnnxRuntimeSplitTests(ITestOutputHelper output)
{
    [Fact]
    public void OcrAndSherpaEachLoadTheirOwnOnnxRuntimeInOneProcess()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Windows ships one onnxruntime.dll for both");
        using var ocr = new RapidScreenOcrEngine(languages: () => ["en"]);
        var pixels = Enumerable.Repeat((byte)255, 320 * 240 * 4).ToArray();
        Assert.Empty(ocr.Recognize(new ScreenFrame("test", new Rectangle(0, 0, 320, 240), 1, 320, 240, 320 * 4, ScreenPixelFormat.Bgra32, pixels),
            TestContext.Current.CancellationToken)!);
        Assert.True(ocr.IsAvailable, "OCR models failed to load");   // a load failure reads as no words and marks the engine failed

        var version = SherpaWakeSpotter.NativeVersion();
        var mapped = File.ReadLines("/proc/self/maps").Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries).Last())
            .Where(p => Path.GetFileName(p) == "libonnxruntime.so").Distinct().ToArray();
        output.WriteLine($"sherpa-onnx {version}; mapped: {string.Join(", ", mapped)}");
        Assert.StartsWith("1.13.", version);
        Assert.Equal(2, mapped.Length);
        Assert.Contains(Path.Combine(SherpaWakeSpotter.LinuxNativeDir, "libonnxruntime.so"), mapped);
    }
}
