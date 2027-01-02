using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.ScreenCapture;
using ConditioningControlPanel.Services;
using SherpaOnnx;
using Xunit;

namespace CCP.Avalonia.Tests;

// Linux ships two ONNX Runtimes (CCP.Avalonia.csproj): OCR's 1.32.0 in the app folder, sherpa-onnx's own 1.24.4 in
// runtimes/linux-x64/native/sherpa/. One shared copy fails one of them ("version `VERS_1.24.4' not found").
// Windows ships one onnxruntime.dll (Microsoft's 1.32.0) for both; a mismatch there is a native crash .NET cannot catch,
// and the voice panic depends on the wake engine. HeadlessSmoke checks the other load order in the published app.
public class OnnxRuntimeSplitTests(ITestOutputHelper output)
{
    private static string Fixture([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "Fixtures", "silero_vad.onnx");

    [DllImport("/usr/lib/libSystem.B.dylib")]
    private static extern uint _dyld_image_count();

    [DllImport("/usr/lib/libSystem.B.dylib")]
    private static extern IntPtr _dyld_get_image_name(uint index);

    [Fact]
    public void OcrAndSherpaEachRunASessionOnTheirOwnOnnxRuntimeInOneProcess()
    {
        // The app's own ONNX Runtime first: OCR on Linux; on Windows (no OCR models) the webcam face detector, same runtime.
        if (OperatingSystem.IsLinux())
        {
            using var ocr = new RapidScreenOcrEngine(languages: () => ["en"]);
            var pixels = Enumerable.Repeat((byte)255, 320 * 240 * 4).ToArray();
            Assert.Empty(ocr.Recognize(new ScreenFrame("test", new Rectangle(0, 0, 320, 240), 1, 320, 240, 320 * 4, ScreenPixelFormat.Bgra32, pixels),
                TestContext.Current.CancellationToken)!);
            Assert.True(ocr.IsAvailable, "OCR models failed to load");   // a load failure reads as no words and marks the engine failed
        }
        else
        {
            using var face = new BlazeFaceDetector(Path.Combine(WebcamTracker.ModelDir, "face_detection_short_range.onnx"),
                Path.Combine(WebcamTracker.ModelDir, "blazeface_anchors.json"));
        }

        var version = SherpaWakeSpotter.NativeVersion();   // also installs the Linux resolver before the VAD's P/Invoke
        Assert.StartsWith("1.13.", version);

        // A real sherpa session: the Silero VAD the wake path gates on (SileroVadGate), fed one second of silence.
        Assert.Equal("9e2449e1087496d8d4caba907f23e0bd3f78d91fa552479bb9c23ac09cbb1fd6",
            Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Fixture()))));
        var config = new VadModelConfig { SampleRate = 16000, NumThreads = 1, Provider = "cpu" };
        config.SileroVad.Model = Fixture();
        config.SileroVad.WindowSize = 512;
        using (var vad = new VoiceActivityDetector(config, bufferSizeInSeconds: 10.0f))
        {
            vad.AcceptWaveform(new float[16000]);
            Assert.False(vad.IsSpeechDetected());
        }

        if (OperatingSystem.IsLinux())
        {
            var mapped = File.ReadLines("/proc/self/maps").Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries).Last())
                .Where(p => Path.GetFileName(p) == "libonnxruntime.so").Distinct().ToArray();
            output.WriteLine($"sherpa-onnx {version}, Silero VAD ran; mapped: {string.Join(", ", mapped)}");
            Assert.Equal(2, mapped.Length);
            Assert.Contains(Path.Combine(SherpaWakeSpotter.LinuxNativeDir, "libonnxruntime.so"), mapped);
        }
        else if (OperatingSystem.IsMacOS())
        {
            // Mach-O images come from dyld. ProcessModule's Windows DLL names cannot identify them.
            var names = Enumerable.Range(0, checked((int)_dyld_image_count()))
                .Select(i => Path.GetFileName(Marshal.PtrToStringUTF8(_dyld_get_image_name((uint)i))))
                .Where(n => n is not null && n.StartsWith("libonnxruntime.", StringComparison.Ordinal)
                    && n.EndsWith(".dylib", StringComparison.Ordinal)).ToArray();
            output.WriteLine($"sherpa-onnx {version}, Silero VAD ran, mapped: {string.Join(", ", names)}");
            Assert.Single(names, n => n == "libonnxruntime.dylib");
            Assert.All(names, n => Assert.True(n is "libonnxruntime.dylib" or "libonnxruntime.1.24.4.dylib"));
            Assert.StartsWith("1.32.", Microsoft.ML.OnnxRuntime.OrtEnv.Instance().GetVersionString());
        }
        else
        {
            var loaded = Process.GetCurrentProcess().Modules.Cast<ProcessModule>()
                .Where(m => string.Equals(m.ModuleName, "onnxruntime.dll", StringComparison.OrdinalIgnoreCase)).ToArray();
            output.WriteLine($"sherpa-onnx {version}, Silero VAD ran; loaded: {string.Join(", ", loaded.Select(m => $"{m.FileName} {m.FileVersionInfo.FileVersion}"))}");
            Assert.StartsWith("1.32.", Assert.Single(loaded).FileVersionInfo.FileVersion);
        }
    }
}
