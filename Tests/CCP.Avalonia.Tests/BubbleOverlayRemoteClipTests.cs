using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Services.Fyp.Online;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class BubbleOverlayRemoteClipTests
{
    private sealed class FakePlayer(Action? onDispose = null) : IDisposable
    {
        public void Dispose() => onDispose?.Invoke();
    }

    private static void EnsureHeadlessApp()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia()
                .WithInterFont()
                .With(AppFonts.Options())
                .ConfigureFonts(AppFonts.Register)
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private static Bitmap SolidBitmap(SKColor color, int size = 32)
    {
        using var bmp = new SKBitmap(size, size);
        bmp.Erase(color);
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
        return new Bitmap(data.AsStream());
    }

    private static string WriteSolidPoster(string dir, SKColor color)
    {
        var path = Path.Combine(dir, ScrolllerDiskCache.FileNameFor($"https://images.scrolller.com/{Guid.NewGuid():N}.png"));
        using var bmp = new SKBitmap(32, 32);
        bmp.Erase(color);
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    private static (byte R, byte G, byte B) SamplePixel(Window window, double x = 0.5, double y = 0.5)
    {
        Dispatcher.UIThread.RunJobs();
        using var frame = window.CaptureRenderedFrame()!;
        var px = Marshal.AllocHGlobal(4);
        try
        {
            frame.CopyPixels(new PixelRect((int)(frame.PixelSize.Width * x), (int)(frame.PixelSize.Height * y), 1, 1), px, 4, 4);
            byte c0 = Marshal.ReadByte(px), c1 = Marshal.ReadByte(px, 1), c2 = Marshal.ReadByte(px, 2);
            return frame.Format == global::Avalonia.Platform.PixelFormats.Rgba8888 ? (c0, c1, c2) : (c2, c1, c0);
        }
        finally { Marshal.FreeHGlobal(px); }
    }

    private static AmbientBubble MakeFlashBubble(int screen = 0) => new()
    {
        Screen = screen,
        X = 0,
        Y = 0,
        Size = 200,
        Angle = 0,
        Scale = 1,
        Fade = 1,
        AmbientTrigger = true,
        Spec = new EffectBubbleSpec { VariantId = "flash", Payload = new FlashPayload() }
    };

    private static async Task WaitForAsync(Func<bool> predicate, int maxSteps = 300)
    {
        for (int i = 0; i < maxSteps && !predicate(); i++)
        {
            await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static async Task WaitForTeardownAsync()
    {
        for (int i = 0; i < 300 && FlashClipPlayer.TearingDown != 0; i++)
        {
            await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
        }
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public Task Remote_clip_starts_player_renders_live_frames_and_falls_back_to_poster_on_eviction() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureHeadlessApp();
        var dir = Directory.CreateTempSubdirectory("ccp-bubble-clip-").FullName;
        var poster = WriteSolidPoster(dir, SKColors.Red);
        var clip = Path.Combine(dir, "clip.mp4");
        File.WriteAllBytes(clip, new byte[16]);
        var marker = "\0" + poster + "\0" + clip + "\0https://v.scrolller.com/test.mp4";

        var s = CoreSettings.Current;
        var savedMotion = s.MotionLevel;
        var savedPick = BubbleOverlay.PickFlashFace;
        var savedCreate = FlashClipPlayer.Create;
        var savedSkip = ChaosFlashOverlay.SkipPlatformChecksForTests;
        var savedImage = BubbleOverlay.Image;
        var savedRenderProof = global::ConditioningControlPanel.Avalonia.RenderProof.Rendering;

        string? startedPath = null;
        Action<Bitmap>? pushFrame = null;
        int disposed = 0;
        var fillerPlayers = new List<FlashClipPlayer>();
        var window = new BubbleOverlayWindow(0, new PixelRect(0, 0, 200, 200), 1) { Width = 200, Height = 200 };
        using var blueFrame = SolidBitmap(SKColors.Blue);
        var b = MakeFlashBubble(screen: 0);

        try
        {
            BubbleOverlay.EndChaos();
            BubbleOverlay.Stop();
            await WaitForTeardownAsync();

            s.MotionLevel = MotionLevel.Full;
            global::ConditioningControlPanel.Avalonia.RenderProof.Rendering = false;
            BubbleOverlay.Image = null;
            ChaosFlashOverlay.SkipPlatformChecksForTests = true;
            BubbleOverlay.PickFlashFace = _ => marker;
            FlashClipPlayer.Create = (path, _, _, show) =>
            {
                if (startedPath == null)
                {
                    startedPath = path;
                    pushFrame = show;
                    return new FakePlayer(() => Interlocked.Increment(ref disposed));
                }
                return new FakePlayer();
            };

            var holders = ScrolllerCreditChip.HolderCount;
            window.Show();
            BubbleOverlay.Field.Bubbles.Add(b);
            BubbleOverlay.LoadFlashFace(b);
            await WaitForAsync(() => BubbleOverlay.TeaseClips.ContainsKey(b));

            Assert.Equal(clip, startedPath);
            Assert.NotNull(pushFrame);
            Assert.True(BubbleOverlay.TeaseFaces.ContainsKey(b));
            Assert.Equal(1, BubbleOverlay.TeaseAnimatedCount);
            Assert.Equal(1, FlashClipPlayer.Budget.Live);
            Assert.Equal(holders + 1, ScrolllerCreditChip.HolderCount);

            // Before any live frame arrives, the static red poster renders.
            window.Sync();
            var posterPx = SamplePixel(window);
            Assert.True(posterPx.R > posterPx.B + 20, $"expected red poster, got {posterPx}");

            // Delivering a live frame updates the rendered bubble face to blue.
            pushFrame!(blueFrame);
            Assert.Same(blueFrame, BubbleOverlay.TeaseClips[b].LiveFrame);
            window.Sync();
            var livePx = SamplePixel(window);
            Assert.True(livePx.B > livePx.R + 20, $"expected blue live frame, got {livePx}");

            // Evicting the bubble's clip player falls back cleanly to the static red poster and frees its slot.
            BubbleOverlay.TeaseClips[b].Player!.Evictable = true;
            for (int i = 0; i < FlashClipPlayer.MaxSharedPlayers; i++)
            {
                var p = FlashClipPlayer.TryStart(clip, 100, 1, _ => { }, () => { }, out _, flash: false);
                if (p != null) fillerPlayers.Add(p);
            }
            Dispatcher.UIThread.RunJobs();
            await WaitForAsync(() => Volatile.Read(ref disposed) == 1);

            Assert.False(BubbleOverlay.TeaseClips.ContainsKey(b));
            Assert.True(BubbleOverlay.TeaseFaces.ContainsKey(b));
            Assert.Equal(0, BubbleOverlay.TeaseAnimatedCount);
            Assert.Equal(holders + 1, ScrolllerCreditChip.HolderCount);

            window.Sync();
            var fallbackPx = SamplePixel(window);
            Assert.True(fallbackPx.R > fallbackPx.B + 20, $"expected red poster fallback after eviction, got {fallbackPx}");

            BubbleOverlay.Field.Bubbles.Remove(b);
            BubbleOverlay.PruneTeaseFaces();
            Assert.False(BubbleOverlay.TeaseFaces.ContainsKey(b));
            Assert.Equal(holders, ScrolllerCreditChip.HolderCount);
        }
        finally
        {
            foreach (var p in fillerPlayers) p.Dispose();
            window.Close();
            BubbleOverlay.EndChaos();
            BubbleOverlay.Stop();
            BubbleOverlay.PickFlashFace = savedPick;
            FlashClipPlayer.Create = savedCreate;
            ChaosFlashOverlay.SkipPlatformChecksForTests = savedSkip;
            BubbleOverlay.Image = savedImage;
            s.MotionLevel = savedMotion;
            global::ConditioningControlPanel.Avalonia.RenderProof.Rendering = savedRenderProof;
            await WaitForTeardownAsync();
            Directory.Delete(dir, true);
        }
        Assert.Equal(0, FlashClipPlayer.Budget.Live);
        Assert.Equal(0, BubbleOverlay.TeaseAnimatedCount);
    });

    [Theory]
    [InlineData(0)] // Pop
    [InlineData(1)] // Stop
    [InlineData(2)] // Panic
    [InlineData(3)] // ClearChaos
    [InlineData(4)] // MotionLevel.Off while playing
    public Task Popping_closing_panic_clear_and_motion_off_dispose_player_and_release_slot(int exitKind) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureHeadlessApp();
        var dir = Directory.CreateTempSubdirectory("ccp-bubble-clip-exit-").FullName;
        var poster = WriteSolidPoster(dir, SKColors.Red);
        var clip = Path.Combine(dir, "clip.mp4");
        File.WriteAllBytes(clip, new byte[16]);
        var marker = "\0" + poster + "\0" + clip + "\0https://v.scrolller.com/exit.mp4";

        var s = CoreSettings.Current;
        var savedMotion = s.MotionLevel;
        var savedPick = BubbleOverlay.PickFlashFace;
        var savedCreate = FlashClipPlayer.Create;
        var savedSkip = ChaosFlashOverlay.SkipPlatformChecksForTests;
        var savedRenderProof = global::ConditioningControlPanel.Avalonia.RenderProof.Rendering;
        var savedHostProvider = BubblePayloadHost.HostProvider;

        int disposed = 0;
        Action<Bitmap>? pushFrame = null;
        using var liveFrame = SolidBitmap(SKColors.Blue);
        var b = MakeFlashBubble(screen: -1);

        try
        {
            BubbleOverlay.EndChaos();
            BubbleOverlay.Stop();
            await WaitForTeardownAsync();

            s.MotionLevel = MotionLevel.Full;
            global::ConditioningControlPanel.Avalonia.RenderProof.Rendering = false;
            ChaosFlashOverlay.SkipPlatformChecksForTests = true;
            BubblePayloadHost.HostProvider = () => null;
            BubbleOverlay.PickFlashFace = _ => marker;
            FlashClipPlayer.Create = (_, _, _, show) =>
            {
                pushFrame = show;
                return new FakePlayer(() => Interlocked.Increment(ref disposed));
            };

            BubbleOverlay.Field.Bubbles.Add(b);
            BubbleOverlay.LoadFlashFace(b);
            await WaitForAsync(() => BubbleOverlay.TeaseClips.ContainsKey(b));
            pushFrame!(liveFrame);
            Assert.Equal(1, FlashClipPlayer.Budget.Live);
            Assert.Equal(1, BubbleOverlay.TeaseAnimatedCount);

            switch (exitKind)
            {
                case 0:
                    BubbleOverlay.Pop(b);
                    Assert.True(b.Popping);
                    Assert.True(BubbleOverlay.TeaseFaces.ContainsKey(b)); // poster stays during pop fade
                    break;
                case 1:
                    BubbleOverlay.Stop();
                    Assert.False(BubbleOverlay.TeaseFaces.ContainsKey(b));
                    break;
                case 2:
                    PanicSurfaces.All.Single(x => x.Id == "bubble-host").Stop(null!);
                    Assert.False(BubbleOverlay.TeaseFaces.ContainsKey(b));
                    break;
                case 3:
                    BubbleOverlay.ClearChaos();
                    Assert.False(BubbleOverlay.TeaseFaces.ContainsKey(b));
                    break;
                case 4:
                    s.MotionLevel = MotionLevel.Off;
                    pushFrame!(liveFrame);
                    Assert.True(BubbleOverlay.TeaseFaces.ContainsKey(b)); // poster stays on screen
                    break;
            }

            Assert.Empty(BubbleOverlay.TeaseClips);
            Assert.Equal(0, FlashClipPlayer.Budget.Live);
            Assert.Equal(0, BubbleOverlay.TeaseAnimatedCount);
            await WaitForAsync(() => Volatile.Read(ref disposed) == 1);
            Assert.Equal(1, Volatile.Read(ref disposed));
        }
        finally
        {
            BubbleOverlay.EndChaos();
            BubbleOverlay.Stop();
            BubbleOverlay.PickFlashFace = savedPick;
            FlashClipPlayer.Create = savedCreate;
            ChaosFlashOverlay.SkipPlatformChecksForTests = savedSkip;
            BubblePayloadHost.HostProvider = savedHostProvider;
            s.MotionLevel = savedMotion;
            global::ConditioningControlPanel.Avalonia.RenderProof.Rendering = savedRenderProof;
            await WaitForTeardownAsync();
            Directory.Delete(dir, true);
        }
        Assert.Equal(0, FlashClipPlayer.Budget.Live);
        Assert.Equal(0, BubbleOverlay.TeaseAnimatedCount);
    });

    [Theory]
    [InlineData(true, false)]  // MotionLevel.Off
    [InlineData(false, true)]  // RenderProof.Rendering
    public Task Motion_off_and_render_proof_keep_static_poster_without_starting_player(bool motionOff, bool renderProof) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureHeadlessApp();
        var dir = Directory.CreateTempSubdirectory("ccp-bubble-clip-gate-").FullName;
        var poster = WriteSolidPoster(dir, SKColors.Red);
        var clip = Path.Combine(dir, "clip.mp4");
        File.WriteAllBytes(clip, new byte[16]);
        var marker = "\0" + poster + "\0" + clip + "\0https://v.scrolller.com/gated.mp4";

        var s = CoreSettings.Current;
        var savedMotion = s.MotionLevel;
        var savedPick = BubbleOverlay.PickFlashFace;
        var savedCreate = FlashClipPlayer.Create;
        var savedSkip = ChaosFlashOverlay.SkipPlatformChecksForTests;
        var savedRenderProof = global::ConditioningControlPanel.Avalonia.RenderProof.Rendering;
        int starts = 0;
        var b = MakeFlashBubble(screen: -1);

        try
        {
            BubbleOverlay.EndChaos();
            BubbleOverlay.Stop();
            await WaitForTeardownAsync();

            s.MotionLevel = motionOff ? MotionLevel.Off : MotionLevel.Full;
            global::ConditioningControlPanel.Avalonia.RenderProof.Rendering = renderProof;
            ChaosFlashOverlay.SkipPlatformChecksForTests = true;
            BubbleOverlay.PickFlashFace = _ => marker;
            FlashClipPlayer.Create = (_, _, _, _) => { Interlocked.Increment(ref starts); return new FakePlayer(); };

            BubbleOverlay.Field.Bubbles.Add(b);
            BubbleOverlay.LoadFlashFace(b);
            await WaitForAsync(() => BubbleOverlay.TeaseFaces.ContainsKey(b));

            Assert.True(BubbleOverlay.TeaseFaces.ContainsKey(b));
            Assert.Empty(BubbleOverlay.TeaseClips);
            Assert.Equal(0, Volatile.Read(ref starts));
            Assert.Equal(0, FlashClipPlayer.Budget.Live);
            Assert.Equal(0, BubbleOverlay.TeaseAnimatedCount);
        }
        finally
        {
            BubbleOverlay.EndChaos();
            BubbleOverlay.Stop();
            BubbleOverlay.PickFlashFace = savedPick;
            FlashClipPlayer.Create = savedCreate;
            ChaosFlashOverlay.SkipPlatformChecksForTests = savedSkip;
            s.MotionLevel = savedMotion;
            global::ConditioningControlPanel.Avalonia.RenderProof.Rendering = savedRenderProof;
            await WaitForTeardownAsync();
            Directory.Delete(dir, true);
        }
    });

    [Fact]
    public Task Exceeding_MaxAnimatedTease_does_not_start_extra_players() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureHeadlessApp();
        var dir = Directory.CreateTempSubdirectory("ccp-bubble-clip-cap-").FullName;
        var poster = WriteSolidPoster(dir, SKColors.Red);
        var clip = Path.Combine(dir, "clip.mp4");
        File.WriteAllBytes(clip, new byte[16]);
        var marker = "\0" + poster + "\0" + clip + "\0https://v.scrolller.com/cap.mp4";

        var s = CoreSettings.Current;
        var saved = (s.MotionLevel, s.PerformanceMode, s.AutoPerformanceMode);
        var savedPick = BubbleOverlay.PickFlashFace;
        var savedCreate = FlashClipPlayer.Create;
        var savedSkip = ChaosFlashOverlay.SkipPlatformChecksForTests;
        var savedRenderProof = global::ConditioningControlPanel.Avalonia.RenderProof.Rendering;
        int starts = 0;

        try
        {
            BubbleOverlay.EndChaos();
            BubbleOverlay.Stop();
            await WaitForTeardownAsync();

            (s.MotionLevel, s.PerformanceMode, s.AutoPerformanceMode) = (MotionLevel.Full, true, false);
            Assert.Equal(PerformanceTier.Performance, AmbientFxCanvas.Env.CurrentTier);
            int expectedCap = Math.Min(BubbleOverlay.MaxAnimatedTease(PerformanceTier.Performance), FlashClipPlayer.MaxSharedPlayers);
            Assert.True(expectedCap > 0);

            global::ConditioningControlPanel.Avalonia.RenderProof.Rendering = false;
            ChaosFlashOverlay.SkipPlatformChecksForTests = true;
            BubbleOverlay.PickFlashFace = _ => marker;
            FlashClipPlayer.Create = (_, _, _, _) => { Interlocked.Increment(ref starts); return new FakePlayer(); };

            var bubbles = new List<AmbientBubble>();
            int total = expectedCap + 3;
            for (int i = 0; i < total; i++)
            {
                var b = MakeFlashBubble(screen: -1);
                bubbles.Add(b);
                BubbleOverlay.Field.Bubbles.Add(b);
                BubbleOverlay.LoadFlashFace(b);
            }
            await WaitForAsync(() => bubbles.All(b => BubbleOverlay.TeaseFaces.ContainsKey(b)));

            Assert.Equal(expectedCap, Volatile.Read(ref starts));
            Assert.Equal(expectedCap, BubbleOverlay.TeaseClips.Count);
            Assert.Equal(expectedCap, BubbleOverlay.TeaseAnimatedCount);
            Assert.Equal(expectedCap, FlashClipPlayer.Budget.Live);

            BubbleOverlay.Stop();
            Assert.Empty(BubbleOverlay.TeaseClips);
            Assert.Equal(0, BubbleOverlay.TeaseAnimatedCount);
            Assert.Equal(0, FlashClipPlayer.Budget.Live);
        }
        finally
        {
            BubbleOverlay.EndChaos();
            BubbleOverlay.Stop();
            BubbleOverlay.PickFlashFace = savedPick;
            FlashClipPlayer.Create = savedCreate;
            ChaosFlashOverlay.SkipPlatformChecksForTests = savedSkip;
            (s.MotionLevel, s.PerformanceMode, s.AutoPerformanceMode) = saved;
            global::ConditioningControlPanel.Avalonia.RenderProof.Rendering = savedRenderProof;
            await WaitForTeardownAsync();
            Directory.Delete(dir, true);
        }
        Assert.Equal(0, FlashClipPlayer.Budget.Live);
        Assert.Equal(0, BubbleOverlay.TeaseAnimatedCount);
    });

    [Fact]
    public Task Bubble_removed_before_async_decode_completes_releases_slot_and_never_starts_player() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureHeadlessApp();
        var dir = Directory.CreateTempSubdirectory("ccp-bubble-clip-race-").FullName;
        var poster = WriteSolidPoster(dir, SKColors.Red);
        var clip = Path.Combine(dir, "clip.mp4");
        File.WriteAllBytes(clip, new byte[16]);
        var marker = "\0" + poster + "\0" + clip + "\0https://v.scrolller.com/race.mp4";

        var s = CoreSettings.Current;
        var savedMotion = s.MotionLevel;
        var savedPick = BubbleOverlay.PickFlashFace;
        var savedCreate = FlashClipPlayer.Create;
        var savedSkip = ChaosFlashOverlay.SkipPlatformChecksForTests;
        var savedRenderProof = global::ConditioningControlPanel.Avalonia.RenderProof.Rendering;
        var gate = new ManualResetEventSlim(false);
        int starts = 0;

        try
        {
            BubbleOverlay.EndChaos();
            BubbleOverlay.Stop();
            await WaitForTeardownAsync();

            s.MotionLevel = MotionLevel.Full;
            global::ConditioningControlPanel.Avalonia.RenderProof.Rendering = false;
            ChaosFlashOverlay.SkipPlatformChecksForTests = true;
            BubbleOverlay.PickFlashFace = _ => { gate.Wait(TimeSpan.FromSeconds(5)); return marker; };
            FlashClipPlayer.Create = (_, _, _, _) => { Interlocked.Increment(ref starts); return new FakePlayer(); };

            var b = MakeFlashBubble(screen: -1);
            BubbleOverlay.Field.Bubbles.Add(b);
            BubbleOverlay.LoadFlashFace(b);
            BubbleOverlay.Field.Bubbles.Remove(b);
            gate.Set();
            await Task.Delay(80);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(0, Volatile.Read(ref starts));
            Assert.Empty(BubbleOverlay.TeaseClips);
            Assert.False(BubbleOverlay.TeaseFaces.ContainsKey(b));
            Assert.Equal(0, BubbleOverlay.TeaseAnimatedCount);
            Assert.Equal(0, FlashClipPlayer.Budget.Live);
        }
        finally
        {
            gate.Set();
            gate.Dispose();
            BubbleOverlay.EndChaos();
            BubbleOverlay.Stop();
            BubbleOverlay.PickFlashFace = savedPick;
            FlashClipPlayer.Create = savedCreate;
            ChaosFlashOverlay.SkipPlatformChecksForTests = savedSkip;
            s.MotionLevel = savedMotion;
            global::ConditioningControlPanel.Avalonia.RenderProof.Rendering = savedRenderProof;
            await WaitForTeardownAsync();
            Directory.Delete(dir, true);
        }
    });

    [Fact]
    public Task Rapid_churn_leaves_zero_leaked_leases_and_slots() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureHeadlessApp();
        var dir = Directory.CreateTempSubdirectory("ccp-bubble-clip-churn-").FullName;
        var poster = WriteSolidPoster(dir, SKColors.Red);
        var clip = Path.Combine(dir, "clip.mp4");
        File.WriteAllBytes(clip, new byte[16]);
        var marker = "\0" + poster + "\0" + clip + "\0https://v.scrolller.com/churn.mp4";

        var s = CoreSettings.Current;
        var savedMotion = s.MotionLevel;
        var savedPick = BubbleOverlay.PickFlashFace;
        var savedCreate = FlashClipPlayer.Create;
        var savedSkip = ChaosFlashOverlay.SkipPlatformChecksForTests;
        var savedRenderProof = global::ConditioningControlPanel.Avalonia.RenderProof.Rendering;
        var savedHostProvider = BubblePayloadHost.HostProvider;
        int created = 0, disposed = 0;

        try
        {
            BubbleOverlay.EndChaos();
            BubbleOverlay.Stop();
            await WaitForTeardownAsync();

            s.MotionLevel = MotionLevel.Full;
            global::ConditioningControlPanel.Avalonia.RenderProof.Rendering = false;
            ChaosFlashOverlay.SkipPlatformChecksForTests = true;
            BubblePayloadHost.HostProvider = () => null;
            BubbleOverlay.PickFlashFace = _ => marker;
            FlashClipPlayer.Create = (_, _, _, _) =>
            {
                Interlocked.Increment(ref created);
                return new FakePlayer(() => Interlocked.Increment(ref disposed));
            };

            for (int round = 0; round < 15; round++)
            {
                var b = MakeFlashBubble(screen: -1);
                BubbleOverlay.Field.Bubbles.Add(b);
                BubbleOverlay.LoadFlashFace(b);
                await WaitForAsync(() => BubbleOverlay.TeaseClips.ContainsKey(b));
                if (round % 3 == 0) BubbleOverlay.Pop(b);
                else if (round % 3 == 1) { BubbleOverlay.Field.Bubbles.Remove(b); BubbleOverlay.PruneTeaseFaces(); }
                else BubbleOverlay.Stop();
                BubbleOverlay.Field.Bubbles.Remove(b);
                BubbleOverlay.PruneTeaseFaces();
            }

            await WaitForAsync(() => Volatile.Read(ref disposed) == Volatile.Read(ref created));
            await WaitForTeardownAsync();

            Assert.Equal(15, Volatile.Read(ref created));
            Assert.Equal(15, Volatile.Read(ref disposed));
            Assert.Empty(BubbleOverlay.TeaseClips);
            Assert.Equal(0, BubbleOverlay.TeaseAnimatedCount);
            Assert.Equal(0, FlashClipPlayer.Budget.Live);
            Assert.Equal(0, FlashClipPlayer.TearingDown);
        }
        finally
        {
            BubbleOverlay.EndChaos();
            BubbleOverlay.Stop();
            BubbleOverlay.PickFlashFace = savedPick;
            FlashClipPlayer.Create = savedCreate;
            ChaosFlashOverlay.SkipPlatformChecksForTests = savedSkip;
            BubblePayloadHost.HostProvider = savedHostProvider;
            s.MotionLevel = savedMotion;
            global::ConditioningControlPanel.Avalonia.RenderProof.Rendering = savedRenderProof;
            await WaitForTeardownAsync();
            Directory.Delete(dir, true);
        }
    });
}
