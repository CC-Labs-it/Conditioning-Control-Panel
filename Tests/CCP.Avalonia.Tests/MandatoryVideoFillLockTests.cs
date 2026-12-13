using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Preview bug 40 (ccp-bugs #1890): the app froze in a Lockdown at the end of a mandatory video.
/// The UI thread sat in <see cref="MandatoryVideoOverlay.Downscale"/> holding the video picture's lock
/// while it waited for the blurred fill's lock, and the render thread, which draws the fill and then the
/// video, waited for the video. A window message re-entered the UI thread into a wait for that render
/// pass, so neither moved again. These replay the render thread's two draws with plain threads.</summary>
public sealed class MandatoryVideoFillLockTests
{
    private static WriteableBitmap Opaque(int w, int h) =>
        new(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);

    [Fact]
    public void DownscaleWaitingForTheFillDoesNotHoldTheVideo() => AvaloniaTestDispatcher.Run(() =>
    {
        LabWebcamStatusTests.Setup();
        using var video = Opaque(64, 36);
        using var fill = Opaque(16, 9);
        using var fillHeld = new ManualResetEventSlim();
        using var releaseFill = new ManualResetEventSlim();

        // The render thread is drawing the fill: it holds the fill's lock.
        var drawFill = new Thread(() =>
        {
            using (fill.Lock())
            {
                fillHeld.Set();
                releaseFill.Wait(TimeSpan.FromSeconds(20));
            }
        }) { IsBackground = true };
        drawFill.Start();
        Assert.True(fillHeld.Wait(TimeSpan.FromSeconds(5)));

        var frame = Task.Run(() => MandatoryVideoOverlay.Downscale(video, fill));
        Thread.Sleep(300);   // a 64 x 36 frame is sampled in well under a millisecond: Downscale is at the fill's lock now
        bool videoFree;
        try
        {
            // Next the render thread draws the video. Before the fix the video's lock was still held here.
            var drawVideo = Task.Run(() => { using (video.Lock()) { } });
            videoFree = drawVideo.Wait(TimeSpan.FromSeconds(2));
        }
        finally { releaseFill.Set(); }

        Assert.True(frame.Wait(TimeSpan.FromSeconds(10)), "Downscale never finished after the fill was released");
        Assert.True(videoFree, "Downscale held the video's lock while it waited for the fill's lock (preview bug 40 deadlock)");
    });

    [Fact]
    public void DownscaleStillAveragesTheFrameIntoTheFill() => AvaloniaTestDispatcher.Run(() =>
    {
        LabWebcamStatusTests.Setup();
        using var video = Opaque(64, 36);
        using var fill = Opaque(16, 9);
        using (var s = video.Lock())
            for (var y = 0; y < 36; y++)
            for (var x = 0; x < 64; x++)
                Marshal.WriteInt32(s.Address + y * s.RowBytes + x * 4, unchecked((int)0xFF1E140Au));   // B 10, G 20, R 30

        MandatoryVideoOverlay.Downscale(video, fill);

        using var d = fill.Lock();
        for (var y = 0; y < 9; y++)
        for (var x = 0; x < 16; x++)
            Assert.Equal(unchecked((int)0xFF1E140Au), Marshal.ReadInt32(d.Address + y * d.RowBytes + x * 4));
    });
}
