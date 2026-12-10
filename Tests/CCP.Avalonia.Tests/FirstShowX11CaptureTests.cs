using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Avalonia.Views.Windows.WelcomeShow;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using SkiaSharp;
using Xunit;
using S = ConditioningControlPanel.Services.FirstShow.FirstShowScript;

namespace CCP.Avalonia.Tests;

// WPF ConditioningControlPanel/Services/FirstShow/FirstShowDesktopWindow.cs:245-247, 394-401,
// FirstShowEffects.cs:121-128, 274-284, 323-326: X11 desktop capture backdrop blur, Wayland veil fallback,
// and close/panic bitmap disposal.
public sealed class FirstShowX11CaptureTests
{
    private static byte[] MakeSplitBgrx(int width, int height)
    {
        var bytes = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 4;
                // Little-endian BGRX with 4th byte 0 to prove opaque wrap ignores padding.
                bytes[i] = (byte)(x < width / 2 ? 255 : 0);
                bytes[i + 2] = (byte)(x < width / 2 ? 0 : 255);
            }
        return bytes;
    }

    // The X11 composer's frame: the monitor at 1/4, even sizes (DesktopFrameRules.SmallSize).
    private static byte[] Small(PixelRect b) => MakeSplitBgrx(Math.Max(2, (b.Width / 4) & ~1), Math.Max(2, (b.Height / 4) & ~1));

    private static SKBitmap RenderToBitmap(FirstShowEffects fx, int width, int height)
    {
        var host = new Window { Width = width, Height = height, Content = fx };
        host.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            using var shot = new RenderTargetBitmap(new PixelSize(width, height));
            using var stream = new MemoryStream();
            shot.Render(fx);
            shot.Save(stream);
            stream.Position = 0;
            return SKBitmap.Decode(stream);
        }
        finally { host.Content = null; host.Close(); }
    }

    private static Task WithSession(string? display, string? wayland, string? sessionType,
        Func<PixelRect, byte[]?> read, Func<Task> body)
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("X11/Wayland session capture runs on Linux only."); return Task.CompletedTask; }
        return AvaloniaTestDispatcher.RunAsync(async () =>
        {
            AmbientBeatLoopsTests.Setup();
            var service = new SettingsService();
            var oldSettings = CoreSettings.ServiceProvider;
            var oldEnv = FirstShowCapture.GetEnv;
            var oldRead = FirstShowCapture.ReadX11;
            CoreSettings.ServiceProvider = () => service;
            FirstShowCapture.GetEnv = name => name switch
            {
                "DISPLAY" => display,
                "WAYLAND_DISPLAY" => wayland,
                "XDG_SESSION_TYPE" => sessionType,
                _ => null,
            };
            FirstShowCapture.ReadX11 = read;
            try { await body(); }
            finally
            {
                FirstShowCapture.ReadX11 = oldRead;
                FirstShowCapture.GetEnv = oldEnv;
                service.SaveImmediate();
                CoreSettings.ServiceProvider = oldSettings;
            }
        });
    }

    [Fact]
    public Task X11CaptureBlursDesktopBackdropIntoFirstShow()
    {
        int reads = 0;
        var bgrx = MakeSplitBgrx(24, 24); // the composer hands back the monitor at 1/4
        return WithSession(":0", null, "x11",
            b => b.Width == 96 && b.Height == 96 ? (Interlocked.Increment(ref reads) > 0 ? bgrx : null) : null,
            () =>
            {
                CoreSettings.Current.MotionLevel = MotionLevel.Full;
                Assert.False(FirstShowCapture.IsWaylandSession());
                Assert.True(FirstShowCapture.IsX11Session());
                Assert.True(FirstShowCapture.CanCaptureX11("XID", new IntPtr(1)));
                Assert.False(FirstShowCapture.CanCaptureX11("XID", IntPtr.Zero));
                Assert.False(FirstShowCapture.CanCaptureX11("Headless", new IntPtr(1)));
                using var fx = new FirstShowEffects(_ => { }, screen: new PixelRect(0, 0, 96, 96),
                    captureAllowed: () => FirstShowCapture.CanCaptureX11("XID", new IntPtr(1)))
                {
                    Width = 96, Height = 96, Particles = () => false, DrawWords = false,
                };
                Assert.True(SpinWait.SpinUntil(() => { fx.Tick(S.DrainAt + .5, .016); return fx.HasDrainFrame; }, TimeSpan.FromSeconds(5)));
                Assert.True(Volatile.Read(ref reads) >= 1);
                using (var drawn = RenderToBitmap(fx, 96, 96))
                {
                    var left = drawn.GetPixel(12, 48);
                    var right = drawn.GetPixel(84, 48);
                    var edge = drawn.GetPixel(47, 48);
                    Assert.True(left.Blue > left.Red * 2, $"Expected blue left side, got {left}");
                    Assert.True(right.Red > right.Blue * 2, $"Expected red right side, got {right}");
                    Assert.True(edge.Red > 0 && edge.Blue > 0, $"Expected blurred center edge, got {edge}");
                    Assert.InRange(left.Alpha, (byte)175, (byte)205);
                }
                // Second beat restarts the pump with melt enabled, animates new frames, and keeps grabbing live (the show windows are never in the frame).
                Assert.True(SpinWait.SpinUntil(() => { fx.Tick(S.DrainDeepAt + .5, .016); return fx.HasDrainFrame; }, TimeSpan.FromSeconds(5)));
                var beat2First = fx.DrainFrame;
                Assert.NotNull(beat2First);
                Assert.True(SpinWait.SpinUntil(() => { fx.Tick(S.DrainDeepAt + .6, .016); return fx.DrainFrame != null && !ReferenceEquals(fx.DrainFrame, beat2First); }, TimeSpan.FromSeconds(5)));
                Assert.ThrowsAny<Exception>(() => beat2First!.Save(Stream.Null));
                Assert.True(Volatile.Read(ref reads) >= 2);
                return Task.CompletedTask;
            });
    }

    [Fact]
    public Task WaylandSessionDetectionMatchesEnvironmentVariables() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var oldEnv = FirstShowCapture.GetEnv;
        try
        {
            void Set(string? display, string? wayland, string? sessionType) =>
                FirstShowCapture.GetEnv = name => name switch
                {
                    "DISPLAY" => display,
                    "WAYLAND_DISPLAY" => wayland,
                    "XDG_SESSION_TYPE" => sessionType,
                    _ => null,
                };

            Set(":0", null, "x11");
            Assert.False(FirstShowCapture.IsWaylandSession());
            Assert.Equal(OperatingSystem.IsLinux(), FirstShowCapture.IsX11Session());
            Assert.Equal(OperatingSystem.IsLinux(), FirstShowCapture.CanCaptureX11("XID", new IntPtr(1)));

            Set(":0", "wayland-0", "x11");
            Assert.True(FirstShowCapture.IsWaylandSession());
            Assert.False(FirstShowCapture.IsX11Session());

            Set(":0", null, "Wayland");
            Assert.True(FirstShowCapture.IsWaylandSession());
            Assert.False(FirstShowCapture.IsX11Session());

            Set(null, null, "x11");
            Assert.False(FirstShowCapture.IsWaylandSession());
            Assert.False(FirstShowCapture.IsX11Session());
        }
        finally { FirstShowCapture.GetEnv = oldEnv; }
        return Task.CompletedTask;
    });

    [Fact]
    public Task X11CaptureHandlesNullBadLengthThrowingAndOffsetMonitorBounds()
    {
        PixelRect? seenBounds = null;
        int calls = 0;
        Func<PixelRect, byte[]?> mode = b =>
        {
            seenBounds = b;
            Interlocked.Increment(ref calls);
            return Small(b);
        };
        return WithSession(":0", null, "x11", b => mode(b), () =>
        {
            var offset = new PixelRect(1920, 1080, 96, 96);
            using (var grabbed = FirstShowCapture.GrabX11(offset))
            {
                Assert.NotNull(grabbed);
                Assert.Equal(offset, seenBounds);
                Assert.Equal(24, grabbed!.Width);
                Assert.Equal(24, grabbed.Height);
            }

            int beforeInvalid = Volatile.Read(ref calls);
            Assert.Null(FirstShowCapture.GrabX11(new PixelRect(0, 0, 0, 96)));
            Assert.Null(FirstShowCapture.GrabX11(new PixelRect(0, 0, 96, -1)));
            Assert.Equal(beforeInvalid, Volatile.Read(ref calls));

            mode = _ => null;
            Assert.Null(FirstShowCapture.GrabX11(new PixelRect(0, 0, 96, 96)));

            mode = _ => new byte[12];
            Assert.Null(FirstShowCapture.GrabX11(new PixelRect(0, 0, 96, 96)));

            int throwCalls = 0;
            mode = _ => { Interlocked.Increment(ref throwCalls); throw new InvalidOperationException("x11 read error"); };
            CoreSettings.Current.MotionLevel = MotionLevel.Full;
            using var fx = new FirstShowEffects(_ => { }, screen: new PixelRect(0, 0, 96, 96),
                captureAllowed: () => FirstShowCapture.CanCaptureX11("XID", new IntPtr(1)))
            {
                Width = 96, Height = 96, Particles = () => false, DrawWords = false,
            };
            fx.Tick(S.DrainAt + .5, .016);
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref throwCalls) >= 1, TimeSpan.FromSeconds(5)));
            fx.Tick(S.DrainAt + .55, .016);
            Assert.False(fx.HasDrainFrame);
            Assert.True(fx.DrainAlpha > .2);
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData("wayland-0", "x11")]
    [InlineData(null, "wayland")]
    public Task WaylandKeepsMilkyVeilAndNeverCallsX11Capture(string? waylandDisplay, string? sessionType)
    {
        int reads = 0;
        return WithSession(":0", waylandDisplay, sessionType,
            _ => { Interlocked.Increment(ref reads); return MakeSplitBgrx(96, 96); },
            () =>
            {
                CoreSettings.Current.MotionLevel = MotionLevel.Full;
                Assert.True(FirstShowCapture.IsWaylandSession());
                Assert.False(FirstShowCapture.IsX11Session());
                Assert.False(FirstShowCapture.CanCaptureX11("XID", new IntPtr(1)));
                var direct = new FirstShowCapture(new PixelRect(0, 0, 96, 96), false);
                using var fx = new FirstShowEffects(_ => { }, screen: new PixelRect(0, 0, 96, 96),
                    captureAllowed: () => FirstShowCapture.CanCaptureX11("XID", new IntPtr(1)))
                {
                    Width = 96, Height = 96, Particles = () => false, DrawWords = false,
                };
                try
                {
                    Thread.Sleep(60);
                    Assert.Null(direct.Take());
                    fx.Tick(S.DrainAt + .5, .016);
                    Assert.False(fx.HasDrainFrame);
                    Assert.True(fx.DrainAlpha > .2);
                    Assert.Equal(0, Volatile.Read(ref reads));
                    using var drawn = RenderToBitmap(fx, 96, 96);
                    var pixel = drawn.GetPixel(48, 48);
                    // Flat milky veil (70/255 alpha), not the ~69% blurred desktop capture.
                    Assert.InRange(pixel.Alpha, (byte)55, (byte)110);
                    Assert.True(Math.Abs(pixel.Red - pixel.Blue) < 40, $"Expected neutral milky veil, got {pixel}");
                }
                finally { direct.Stop(); }
                return Task.CompletedTask;
            });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task CloseAndPanicDisposeCapturedBlurredBitmapCleanly(bool viaPanicStop) =>
        WithSession(":0", null, "x11", Small, async () =>
        {
            try
            {
                CoreSettings.Current.MotionLevel = MotionLevel.Off;
                CoreSettings.Current.MasterVolume = 0;
                FirstShowService.RequireClickThrough = false;
                Assert.True(FirstShowService.Open());
                var stage = FirstShowService.Window!;
                stage.CaptureExcluded = _ => FirstShowCapture.CanCaptureX11("XID", new IntPtr(1));
                double t = 0;
                stage.Clock = () => t;
                await stage.Bundled();
                var fx = stage.Effects!;
                Assert.NotNull(fx);
                stage.Start();
                t = S.DrainAt + .5;
                Assert.True(SpinWait.SpinUntil(() => { stage.Frame(); return fx.HasDrainFrame; }, TimeSpan.FromSeconds(5)));
                var capturedBitmap = fx.DrainFrame;
                Assert.NotNull(capturedBitmap);
                if (viaPanicStop) Assert.True(FirstShowService.Stop());
                else stage.OnStopKey(stage, new KeyEventArgs { Key = Key.Escape });
                Dispatcher.UIThread.RunJobs();
                Assert.False(FirstShowService.IsActive);
                Assert.Null(stage.Effects);
                Assert.False(fx.HasDrainFrame);
                Assert.Null(fx.DrainFrame);
                Assert.ThrowsAny<Exception>(() => capturedBitmap!.Save(Stream.Null));
            }
            finally
            {
                FirstShowService.Stop();
                FirstShowService.RequireClickThrough = true;
                EmiDeskService.Instance.Window?.ShutDown();
                Dispatcher.UIThread.RunJobs();
            }
        });
}
