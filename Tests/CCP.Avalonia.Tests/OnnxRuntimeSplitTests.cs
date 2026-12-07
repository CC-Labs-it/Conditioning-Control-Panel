using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services;
using OpenCvSharp;
using SherpaOnnx;
using Xunit;

namespace CCP.Avalonia.Tests;

// The wake engine (and the voice panic behind it) runs sherpa-onnx 1.13.3, which needs ONNX Runtime C API 24, beside the
// webcam's own Microsoft.ML.OnnxRuntime in one process (CCP.Avalonia.csproj). Linux: sherpa's lib and its own 1.24.4
// runtime live in runtimes/linux-x64/native/sherpa/, the app's runtime stays in the app folder. Windows: one
// onnxruntime.dll serves both, so it must serve API 24; a mismatch there is a native crash .NET cannot catch.
// HeadlessSmoke checks the other load order (sherpa first) in the published app.
public class OnnxRuntimeSplitTests(ITestOutputHelper output)
{
    private static string Fixture([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "Fixtures", "silero_vad.onnx");

    [Fact]
    public void WebcamAndSherpaEachRunASessionInOneProcess()
    {
        // The app's own ONNX Runtime first: the webcam face detector.
        using var face = new BlazeFaceDetector(Path.Combine(WebcamTracker.ModelDir, "face_detection_short_range.onnx"),
            Path.Combine(WebcamTracker.ModelDir, "blazeface_anchors.json"));
        using var bgr = new Mat(480, 640, MatType.CV_8UC3, new Scalar(90, 120, 160));
        Assert.Null(face.Detect(bgr));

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
        Assert.Null(face.Detect(bgr));   // the webcam session still runs after sherpa's

        if (OperatingSystem.IsLinux())
        {
            var mapped = File.ReadLines("/proc/self/maps").Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries).Last())
                .Where(p => Path.GetFileName(p) == "libonnxruntime.so").Distinct().ToArray();
            output.WriteLine($"sherpa-onnx {version}, Silero VAD ran; mapped: {string.Join(", ", mapped)}");
            Assert.Equal(2, mapped.Length);
            Assert.Contains(Path.Combine(SherpaWakeSpotter.LinuxNativeDir, "libonnxruntime.so"), mapped);
        }
        else
        {
            var loaded = Process.GetCurrentProcess().Modules.Cast<ProcessModule>()
                .Where(m => string.Equals(m.ModuleName, "onnxruntime.dll", StringComparison.OrdinalIgnoreCase)).ToArray();
            output.WriteLine($"sherpa-onnx {version}, Silero VAD ran; loaded: {string.Join(", ", loaded.Select(m => $"{m.FileName} {m.FileVersionInfo.FileVersion}"))}");
            var file = Assert.Single(loaded).FileVersionInfo;
            Assert.True(file.FileMajorPart > 1 || file.FileMinorPart >= 24, $"onnxruntime.dll {file.FileVersion} has no C API 24");
            // This RID-less build loads whichever runtimes/win-x64/native copy has the higher file version (sherpa's 1.24.4 on
            // the old head too), but a win-x64 publish ships Microsoft.ML.OnnxRuntime's own onnxruntime.dll in the app folder
            // (its props copy it there), same version as its managed assembly: that one must serve API 24 as well.
            var managed = typeof(Microsoft.ML.OnnxRuntime.InferenceSession).Assembly.GetName().Version!;
            Assert.True(managed >= new Version(1, 24), $"Microsoft.ML.OnnxRuntime {managed} ships an onnxruntime.dll without C API 24");
        }
    }
}
