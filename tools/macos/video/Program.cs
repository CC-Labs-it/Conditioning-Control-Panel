using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services;
using LibVLCSharp.Shared;

internal static class Program
{
    private static readonly string Sandbox = Environment.GetEnvironmentVariable("CCP_USERDATA_DIR") ?? "";

    // Write only probe-owned metrics. Native stdout and exception messages can contain paths.
    private static void Record(string line) =>
        File.AppendAllText(Path.Combine(Sandbox, "metrics.txt"), line + "\n");

    public static int Main()
    {
        if (!OperatingSystem.IsMacOSVersionAtLeast(15) || RuntimeInformation.ProcessArchitecture != Architecture.Arm64
            || !Path.IsPathFullyQualified(Sandbox) || !File.Exists(Path.Combine(Sandbox, "pattern.y4m")))
            return 1;

        var stage = "headless";
        try
        {
            AppBuilder.Configure<Application>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();

            stage = "initialize";
            string lib = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../Resources/libvlc/osx-arm64/lib"));
            Core.Initialize(lib);
            stage = "engine";
            string result;
            using (var engine = new LibVLC("--quiet", "--ignore-config", "--no-video-title-show",
                "--no-sub-autodetect-file", "--no-lua", "--no-plugins-cache"))
            {
                stage = "origin";
                VerifyOrigin(lib);
                var version = Regex.Match(engine.Version.ToString(), @"^\d+(?:\.\d+)+").Value;
                Record($"native=bundled version={version}");
                stage = "devices";
                using var player = new MediaPlayer(engine);
                int devices;
                try
                {
                    devices = player.AudioOutputDeviceEnum?.Count() ?? 0;
                    Record($"output_candidates={devices}");
                }
                catch (Exception e) when (e is NotSupportedException or VLCException)
                {
                    devices = 0;
                    Record("output_candidates=unsupported");
                }

                stage = "playback";
                bool played = Play(engine, player);
                result = !played ? "playback_unsupported" : devices == 0 ? "played_no_devices" : "played";
                stage = "dispose";
            }
            Record($"result={result}");
            return 0;
        }
        catch (Exception e) when ((stage is "initialize" or "engine") &&
            e is VLCException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            Record($"native={stage}_{e.GetType().Name}");
            Record("result=native_unsupported");
            return 0;
        }
        catch (Exception e)
        {
            Record($"error={stage}_{e.GetType().Name}");
            return 1;
        }
    }

    private static bool Play(LibVLC engine, MediaPlayer player)
    {
        using var media = new Media(engine, Path.Combine(Sandbox, "pattern.y4m"), FromType.FromPath);
        media.AddOption(LibVlcSilence.NoAudioOption);
        WriteableBitmap? bitmap = null;
        bool first = false, reversed = false, playing = false;
        long elapsed = 0;
        var sink = new VlcFrameSink(player, () => media, b => bitmap = b, Sample);
        void Sample()
        {
            if (bitmap?.PixelSize != new PixelSize(160, 96)) return;
            using var fb = bitmap.Lock();
            var row = fb.Address + 48 * fb.RowBytes;
            // Neutral chroma. The left and right luma bars swap once, halfway through.
            int delta = Marshal.ReadByte(row, 40 * 4) - Marshal.ReadByte(row, 120 * 4);
            if (delta < -60) first = true;
            if (first && delta > 60) reversed = true;
        }

        try
        {
            bool accepted = player.Play(media);
            var clock = Stopwatch.StartNew();
            while (accepted && clock.Elapsed < TimeSpan.FromSeconds(8))
            {
                Dispatcher.UIThread.RunJobs();
                playing |= player.IsPlaying;
                elapsed = Math.Max(elapsed, player.Time);
                if (player.State is VLCState.Ended or VLCState.Error) break;
                Thread.Sleep(10);
            }
            var state = player.State;
            var size = bitmap?.PixelSize ?? default;
            Record($"accepted={accepted} playing={playing} state={state} max_time_ms={elapsed} waited_ms={clock.ElapsedMilliseconds}");
            Record($"bitmap={size.Width}x{size.Height} frames={sink.FrameCount} first={first} reversed={reversed}");
            return accepted && playing && elapsed > 0 && state == VLCState.Ended &&
                size == new PixelSize(160, 96) && sink.FrameCount >= 2 && reversed;
        }
        finally
        {
            sink.Detach();
            player.Stop();
            sink.Free();
            if (!sink.Freed) throw new InvalidOperationException();
            Record("sink=freed");
        }
    }

    // Reject a false positive if an installed VLC supplied either library.
    [DllImport("/usr/lib/libSystem.B.dylib")]
    private static extern uint _dyld_image_count();
    [DllImport("/usr/lib/libSystem.B.dylib")]
    private static extern IntPtr _dyld_get_image_name(uint index);

    private static void VerifyOrigin(string lib)
    {
        var required = new HashSet<string> { "libvlc.dylib", "libvlccore.dylib" };
        uint count = _dyld_image_count();
        for (uint i = 0; i < count; i++)
        {
            var path = Marshal.PtrToStringUTF8(_dyld_get_image_name(i));
            if (path == null || !required.Contains(Path.GetFileName(path))) continue;
            if (Path.GetDirectoryName(Path.GetFullPath(path)) != lib) throw new InvalidOperationException();
            required.Remove(Path.GetFileName(path));
        }
        if (required.Count != 0) throw new InvalidOperationException();
    }
}
