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
    [InlineData("90", 240, 320)]
    [InlineData("180", 320, 240)]
    [InlineData("270", 240, 320)]
    public Task A_rotated_clip_shows_in_its_rotated_shape(string degrees, int width, int height) => Play(
        "clip.mp4", "-display_rotation " + degrees + " -i {src} -c copy", w => FrameOf(w, width, height));

    [Theory]
    [InlineData("clip.ts", "-c:v mpeg2video")]
    [InlineData("clip.ogv", "-c:v libtheora")]
    public Task Transport_streams_and_ogg_video_play_as_video(string name, string codec) => Play(
        name, "-i {src} " + codec, w => FrameOf(w, 320, 240));

    // MPEG program streams give their size and pixel shape only after VLC has asked for the picture format.
    [Fact]
    public Task An_anamorphic_clip_is_drawn_at_its_display_shape() => Play(
        "clip.mpg", "-i {src} -vf scale=720:576,setsar=64/45 -c:v mpeg2video", async w =>
        {
            var frame = await FrameOf(w, 1024, 576);   // Avalonia ignores a bitmap's DPI ratio when drawing
            // The whole picture fills it: testsrc's right edge is not left black.
            using var fb = frame.Lock();
            var row = fb.Address + 40 * fb.RowBytes;
            Assert.NotEqual(0, System.Runtime.InteropServices.Marshal.ReadInt32(row + (fb.Size.Width - 8) * 4) & 0xFFFFFF);
        });

    // VLC asks for the format again midway, while the track still describes the first half.
    [Fact]
    public Task A_resolution_change_midway_resizes_the_picture() => Play(
        "clip.ts", "-i {src} -t 2 -c:v mpeg2video", async w =>
        {
            await FrameOf(w, 320, 240);
            await FrameOf(w, 640, 360);
        }, "-i {src} -t 2 -vf scale=640:360,setsar=1 -output_ts_offset 2 -c:v mpeg2video");

    // VLC's own mp4 demuxer ends before the only frame is shown when the codec reorders frames.
    [Fact]
    public Task A_clip_of_one_frame_shows_that_frame() => Play(
        "clip.mp4", "-i {src} -frames:v 1 -c:v mpeg4 -bf 2", async w => await FirstFrame(w));

    /// <summary>ccp-bugs #1979: a frame is copied and uploaded whole, so it is never larger than what can be shown of it.</summary>
    [Theory]
    [InlineData(1920, 1080, 640, 360, 640, 360)]      // a floating window a third of the screen wide
    [InlineData(3840, 2160, 1920, 1080, 1920, 1080)]  // 4K on a 1080p screen
    [InlineData(1080, 1920, 1920, 1080, 608, 1080)]   // upright on a wide screen: fitted whole
    [InlineData(1920, 1080, 1366, 768, 1366, 768)]
    [InlineData(1280, 720, 1920, 1080, 1280, 720)]    // never enlarged
    [InlineData(1920, 1080, 1800, 1012, 1920, 1080)]  // hardly smaller: VLC's unscaled path is the faster one
    [InlineData(1920, 1080, 0, 0, 1920, 1080)]        // size not known: as before
    public void A_frame_is_no_larger_than_the_screen_can_show(int width, int height, int largestW, int largestH, int shownW, int shownH) =>
        Assert.Equal(((uint)shownW, (uint)shownH), VlcFrameSink.Within(new PixelSize(largestW, largestH), (uint)width, (uint)height));

    private static async Task<WriteableBitmap> FirstFrame(MiniPlayerWindow w)
    {
        for (var i = 0; i < 100 && w.VideoFrame == null; i++) await Task.Delay(50);
        return w.VideoFrame ?? throw new Xunit.Sdk.XunitException("no frame decoded within 5 s");
    }

    /// <summary>The first frame or two can still come before VLC knows the track's shape, so wait for it.</summary>
    private static async Task<WriteableBitmap> FrameOf(MiniPlayerWindow w, int width, int height)
    {
        await FirstFrame(w);
        for (var i = 0; i < 100 && w.VideoFrame!.PixelSize != new PixelSize(width, height); i++) await Task.Delay(50);
        Assert.Equal(new PixelSize(width, height), w.VideoFrame!.PixelSize);
        return w.VideoFrame;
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
