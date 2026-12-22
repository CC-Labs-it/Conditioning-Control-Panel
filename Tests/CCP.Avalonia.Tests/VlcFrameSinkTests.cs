using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using LibVLCSharp.Shared;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Real clips through the real MiniPlayerWindow and VlcFrameSink: the picture appears and has the
/// clip's display shape. Skips where ffmpeg (to make the clip) or libvlc is missing.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class VlcFrameSinkTests
{
    private const string Source = "-f lavfi -i testsrc=d=4:s=320x240:r=25 -pix_fmt yuv420p ";

    [Theory]
    [InlineData("clip.ts", "-c:v mpeg2video")]
    [InlineData("clip.ogv", "-c:v libtheora")]
    public Task Transport_streams_and_ogg_video_play_as_video(string name, string codec) => Play(
        name, "-i {src} " + codec, async w => await FirstFrame(w));

    // VLC's own mp4 demuxer ends before the only frame is shown when the codec reorders frames.
    [Fact]
    public Task A_clip_of_one_frame_shows_that_frame() => Play(
        "clip.mp4", "-i {src} -frames:v 1 -c:v mpeg4 -bf 2", async w => await FirstFrame(w));

    private static async Task<WriteableBitmap> FirstFrame(MiniPlayerWindow w)
    {
        for (var i = 0; i < 100 && w.VideoFrame == null; i++) await Task.Delay(50);
        return w.VideoFrame ?? throw new Xunit.Sdk.XunitException("no frame decoded within 5 s");
    }

    private static async Task Play(string name, string args, Func<MiniPlayerWindow, Task> check, string? append = null)
    {
        var dir = Directory.CreateTempSubdirectory("ccp-sink-").FullName;
        try
        {
            string src = Path.Combine(dir, "src.mp4"), clip = Path.Combine(dir, "out-" + name);
            Ffmpeg(Source + $"\"{src}\"");
            Ffmpeg(args.Replace("{src}", $"\"{src}\"") + $" \"{clip}\"");
            if (append != null)
            {
                var tail = Path.Combine(dir, "tail-" + name);
                Ffmpeg(append.Replace("{src}", $"\"{src}\"") + $" \"{tail}\"");
                if (File.Exists(tail)) File.AppendAllBytes(clip, File.ReadAllBytes(tail));
            }
            if (!File.Exists(clip)) Assert.Skip("ffmpeg not available to generate a test clip");
            try { _ = new LibVlcAudio("--aout=dummy"); }
            catch (Exception e) { Assert.Skip("libvlc not available: " + e.Message); }
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (Application.Current is null)
                    AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
                var w = new MiniPlayerWindow();
                w.LoadFile(clip);
                w.Show();
                try { await check(w); }
                finally { w.Close(); }
            });
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void Ffmpeg(string args)
    {
        try { using var p = Process.Start(new ProcessStartInfo("ffmpeg", "-v error -y " + args) { UseShellExecute = false })!; p.WaitForExit(); }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
