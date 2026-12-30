using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>win-corner-gif: the standalone corner overlays (WPF CornerGifService) driven from the Corner GIFs
/// dialog: enable -> click-through topmost window in the picked corner, animating; a second slot in the same
/// corner waits the 400 ms stagger and sits 40 DIP in; panic closes both without touching the settings; a
/// surviving sentinel force-disables the slots at the next start.</summary>
public sealed class CornerGifOverlayTests
{
    // 4x4, three frames, 30 ms each (same PIL-made GIF as SpiralOverlayTests).
    private const string TinyGif =
        "R0lGODlhBAAEAIEAAP8AAAAAAAAAAAAAACH/C05FVFNDQVBFMi4wAwEAAAAh+QQAAwAAACwAAAAABAAEAAAICQABCBxIsCCAgAAh+QQBAwABACwAAAAABAAEAIEA/wAAAAAAAAAAAAAICQABCBxIsCCAgAAh+QQBAwABACwAAAAABAAEAIEAAP8AAAAAAAAAAAAICQABCBxIsCCAgAA7";

    private sealed class SteppedClock : TimeProvider
    {
        public long Now = TimeSpan.FromSeconds(10).Ticks;
        public override long GetTimestamp() => Now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    [Fact]
    public async Task DialogToggleShowsCornerOverlaysStaggeredAndPanicAndSentinelStopThem()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-cornergif-").FullName;
        var gif = Path.Combine(dir, "tiny.gif");
        File.WriteAllBytes(gif, Convert.FromBase64String(TinyGif));
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var s = CoreSettings.Current;
            var saved = (s.CornerGifOverlays, s.PanicKeyEnabled, s.PanicKey);
            var handler = CoreCornerGif.RefreshHandler;
            var clock = new SteppedClock();
            var shell = new MainShellWindow();
            CornerGifWindow? dialog = null;
            shell.Show();
            try
            {
                CornerGifOverlay.StopAll();
                CornerGifOverlay.Clock = clock;
                CornerGifOverlay.SkipPlatformChecksForTests = true;
                CornerGifOverlay.ManualFramesForTests = true;
                CornerGifOverlay.Seed(() => shell);
                CoreEngine.Start();
                (s.PanicKeyEnabled, s.PanicKey) = (true, "F8");
                s.CornerGifOverlays = new List<CornerGifOverlaySetting>
                {
                    new() { GifPath = gif, Position = CornerPosition.BottomRight, Size = 200, Opacity = 50 },
                    new() { GifPath = gif, Position = CornerPosition.BottomRight, Size = 100, Opacity = 30 },
                };

                // The user path: Corner GIFs dialog, slot 1's switch on.
                dialog = new CornerGifWindow();
                dialog.Show();
                var toggles = dialog.GetLogicalDescendants().OfType<CheckBox>().ToList();
                toggles[0].IsChecked = true;
                await Settle();
                Assert.Equal(new[] { 0 }, CornerGifOverlay.ShownSlots);
                var w = CornerGifOverlay.WindowFor(0)!;
                var screen = shell.Screens.Primary ?? shell.Screens.All[0];
                double k = screen.Scaling;
                Assert.True(w.Topmost && !w.ShowInTaskbar && !w.ShowActivated && !w.IsHitTestVisible);
                Assert.Equal(0.5, w.Spiral.Opacity, 3);
                Assert.Equal(screen.Bounds.Right - (int)Math.Round(200 * k), w.Position.X);
                Assert.Equal(screen.Bounds.Bottom - (int)Math.Round(200 * k), w.Position.Y);
                Assert.True(File.Exists(CornerGifOverlay.SentinelPath));
                var first = w.Spiral.Source;
                CornerGifOverlay.Advance(0);
                Assert.Equal(1, CornerGifOverlay.FrameIndexFor(0));
                Assert.NotSame(first, w.Spiral.Source);

                // Slot 2 in the same corner: a full rebuild, slot 2 waits out the 400 ms stagger.
                toggles[1].IsChecked = true;
                await Settle();
                Assert.Equal(new[] { 0 }, CornerGifOverlay.ShownSlots);
                clock.Now += TimeSpan.FromMilliseconds(CornerGifPlanner.StaggerMs).Ticks;
                CornerGifOverlay.Pump();
                await Settle();
                Assert.Equal(new[] { 0, 1 }, CornerGifOverlay.ShownSlots.OrderBy(i => i));
                var w2 = CornerGifOverlay.WindowFor(1)!;
                Assert.Equal(screen.Bounds.Right - (int)Math.Round((100 + 40) * k), w2.Position.X);   // same-corner nudge

                // Panic: both close, the switches stay on (a panic does not reconfigure the app).
                shell.HandlePanicKeyPress(new DateTime(2026, 1, 1, 12, 0, 0));
                Assert.Empty(CornerGifOverlay.ShownSlots);
                Assert.False(CornerGifOverlay.HasActiveOverlays);
                Assert.False(File.Exists(CornerGifOverlay.SentinelPath));
                Assert.True(s.CornerGifOverlays.All(o => o.Enabled));

                // #709: a launch that finds the sentinel force-disables the slots instead of replaying them.
                File.WriteAllText(CornerGifOverlay.SentinelPath, "x");
                CornerGifOverlay.RestoreOnStartup(shell);
                await Settle();
                Assert.Empty(CornerGifOverlay.ShownSlots);
                Assert.True(s.CornerGifOverlays.All(o => !o.Enabled));
                Assert.False(File.Exists(CornerGifOverlay.SentinelPath));
            }
            finally
            {
                dialog?.Close();
                CornerGifOverlay.StopAll();
                CoreEngine.Stop();
                CornerGifOverlay.SkipPlatformChecksForTests = false;
                CornerGifOverlay.ManualFramesForTests = false;
                CornerGifOverlay.Clock = TimeProvider.System;
                CoreCornerGif.RefreshHandler = handler;
                (s.CornerGifOverlays, s.PanicKeyEnabled, s.PanicKey) = saved;
                shell.Close();
                Directory.Delete(dir, true);
            }
        });
    }

    /// <summary>WPF CornerGifMedia.Attach (:162-168) + AnimatedWebp.DecodeFramesCore (:167-245): the frames decode to
    /// the overlay's physical long edge held to 64..512 px, and play at the kept frames' AVERAGE delay, where valid
    /// fast delays (10-20 ms) play smoothly and corrupt delays under 10 ms (0 ms) read as 100 ms.</summary>
    [Fact]
    public Task CornerFramesDecodeAtTheWpfSizeAndPlayAtTheWpfSpeed() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        Assert.Equal(64, CornerGifOverlay.DecodeLongSide(new PixelRect(0, 0, 20, 10)));
        Assert.Equal(300, CornerGifOverlay.DecodeLongSide(new PixelRect(0, 0, 300, 200)));
        Assert.Equal(512, CornerGifOverlay.DecodeLongSide(new PixelRect(0, 0, 600, 400)));

        var dir = Directory.CreateTempSubdirectory("ccp-cornergif-speed-").FullName;
        try
        {
            var bytes = Convert.FromBase64String(TinyGif);
            var gif30 = Path.Combine(dir, "thirty.gif");
            File.WriteAllBytes(gif30, bytes);
            // Every graphic control extension (21 F9 04 flags lo hi): 1 centisecond (10 ms) a frame.
            var fast = (byte[])bytes.Clone();
            for (var i = 0; i + 5 < fast.Length; i++)
                if (fast[i] == 0x21 && fast[i + 1] == 0xF9 && fast[i + 2] == 0x04) { fast[i + 4] = 1; fast[i + 5] = 0; }
            var gif10 = Path.Combine(dir, "ten.gif");
            File.WriteAllBytes(gif10, fast);
            // Zero centiseconds (corrupt 0 ms) -> falls back to 100 ms.
            var zero = (byte[])bytes.Clone();
            for (var i = 0; i + 5 < zero.Length; i++)
                if (zero[i] == 0x21 && zero[i + 1] == 0xF9 && zero[i + 2] == 0x04) { zero[i + 4] = 0; zero[i + 5] = 0; }
            var gif0 = Path.Combine(dir, "zero.gif");
            File.WriteAllBytes(gif0, zero);

            var (frames30, delay30) = CornerGifOverlay.DecodeCorner(gif30, new PixelRect(0, 0, 300, 300));
            Assert.Equal(3, frames30.Count);
            Assert.Equal(30, delay30.TotalMilliseconds, 3);
            var (frames10, delay10) = CornerGifOverlay.DecodeCorner(gif10, new PixelRect(0, 0, 300, 300));
            Assert.Equal(3, frames10.Count);
            Assert.Equal(10, delay10.TotalMilliseconds, 3);
            var (frames0, delay0) = CornerGifOverlay.DecodeCorner(gif0, new PixelRect(0, 0, 300, 300));
            Assert.Equal(3, frames0.Count);
            Assert.Equal(100, delay0.TotalMilliseconds, 3);
            foreach (var f in frames30.Concat(frames10).Concat(frames0)) f.Dispose();
        }
        finally { Directory.Delete(dir, true); }
        return Task.CompletedTask;
    });

    /// <summary>P04: the seam is seeded from App startup, not only by this test.</summary>
    [Fact]
    public void AppStartupSeedsTheSurfaceAndRestores()
    {
        var src = System.Text.RegularExpressions.Regex.Replace(   // P23: comments never count
            File.ReadAllText(Path.Combine(Root(), "CCP.Avalonia", "App.axaml.cs")), @"//[^\n]*|/\*.*?\*/", " ",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        Assert.Contains("CornerGifOverlay.Seed(", src);
        Assert.Contains("CornerGifOverlay.RestoreOnStartup(", src);
    }

    private static async Task Settle()
    {
        // The dialog's 150 ms debounce is bypassed by a switch (ApplyLiveAll); the seam posts.
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            while (CornerGifOverlay.LastDecode is { IsCompleted: false } d) await d;
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static string Root([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
