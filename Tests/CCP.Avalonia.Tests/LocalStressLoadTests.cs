using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.LocalLlm;
using Newtonsoft.Json;
using SkiaSharp;
using Xunit;
using Words = System.Collections.Generic.IReadOnlyList<ConditioningControlPanel.Avalonia.Platform.ScreenOcrService.Word>;

namespace CCP.Avalonia.Tests;

/// <summary>The load of the local AI stress test, headless: generated clips and pictures in the real players and overlays.</summary>
public sealed class LocalStressLoadTests
{
    private sealed class Stage
    {
        public required string Clip, Root;
        public required Window Host;
        public int Reads;
        public LocalStressLoad Load(int videos = 3, string? broken = null, Func<CancellationToken, Task<Words>>? read = null) =>
            new([.. broken == null ? Array.Empty<string>() : [broken], .. Enumerable.Repeat(Clip, videos)], true,
                read ?? (_ => { Interlocked.Increment(ref Reads); return Task.FromResult<Words>([]); }), () => Host)
            { StartLimit = TimeSpan.FromSeconds(5) };
    }

    private static async Task With(Func<Stage, Task> body)
    {
        var root = Directory.CreateTempSubdirectory("ccp-stress-load-").FullName;
        try
        {
            var clip = Path.Combine(root, "clip.mp4");
            try
            {
                using var ff = Process.Start(new ProcessStartInfo("ffmpeg", $"-v error -f lavfi -i testsrc=d=2:s=320x240:r=25 -pix_fmt yuv420p \"{clip}\"") { UseShellExecute = false })!;
                ff.WaitForExit();
            }
            catch (Exception) { }
            if (!File.Exists(clip)) Assert.Skip("ffmpeg not available to generate a test clip");
            try { _ = new LibVlcAudio("--aout=dummy"); }
            catch (Exception e) { Assert.Skip("libvlc not available: " + e.Message); }
            Directory.CreateDirectory(Path.Combine(root, "images"));
            for (var i = 0; i < 3; i++)
            {
                using var bitmap = new SKBitmap(64, 64);
                bitmap.Erase(new SKColor((byte)(80 * i), 120, 200));
                using var data = bitmap.Encode(SKEncodedImageFormat.Png, 90);
                File.WriteAllBytes(Path.Combine(root, "images", $"{i}.png"), data.ToArray());
            }
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (Application.Current is null)
                    AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
                var saved = (SharedOverlayHost.Configure, SpiralOverlay.SkipPlatformChecksForTests, PinkFilterOverlay.SkipPlatformChecksForTests,
                    FlashOverlay.OverlaysAvailable, FlashOverlay.Present, CorePaths.EffectiveAssetsProvider, CoreSession.IsEngineRunningProvider);
                var host = new Window { Width = 400, Height = 300 };
                try
                {
                    SharedOverlayHost.Configure = (w, _) => { (w.Width, w.Height) = (600, 400); return true; };
                    SpiralOverlay.SkipPlatformChecksForTests = PinkFilterOverlay.SkipPlatformChecksForTests = true;
                    FlashOverlay.OverlaysAvailable = () => true;
                    FlashOverlay.Present = (_, _, _) => true;
                    CorePaths.EffectiveAssetsProvider = () => root;
                    CoreSession.IsEngineRunningProvider = () => false;   // as in the app: without it the saved spiral setting alone shows a spiral
                    FlashOverlay.CloseAll(final: false);
                    host.Show();
                    await body(new Stage { Clip = clip, Root = root, Host = host });
                }
                finally
                {
                    LocalStressLoad.StopCurrent();
                    Dispatcher.UIThread.RunJobs();
                    FlashOverlay.CloseAll(final: false);
                    SpiralOverlay.CloseAll();
                    PinkFilterOverlay.CloseAll();
                    host.Close();
                    (SharedOverlayHost.Configure, SpiralOverlay.SkipPlatformChecksForTests, PinkFilterOverlay.SkipPlatformChecksForTests,
                        FlashOverlay.OverlaysAvailable, FlashOverlay.Present, CorePaths.EffectiveAssetsProvider, CoreSession.IsEngineRunningProvider) = saved;
                }
            });
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task Until(Func<bool> done, string what)
    {
        var limit = Stopwatch.StartNew();
        while (!done()) { Assert.True(limit.Elapsed < TimeSpan.FromSeconds(20), what); await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
    }

    private static async Task Down(int players)
    {
        string Left() => string.Join(", ", new[]
        {
            (LocalStressLoad.IsUp, "the load"), (InlineLoopVideo.LivePlayers != players, "a video"), (FlashOverlay.OnScreen > 0, "a flash"),
            (SpiralOverlay.HasTimedPayload || SpiralOverlay.IsShowing, "the spiral"), (PinkFilterOverlay.HasTimedPayload || PinkFilterOverlay.IsShowing, "the tint"),
        }.Where(p => p.Item1).Select(p => p.Item2));
        var limit = Stopwatch.StartNew();
        while (Left() is { Length: > 0 } left) { Assert.True(limit.Elapsed < TimeSpan.FromSeconds(20), "still up: " + left); await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
    }

    [Fact]
    public Task EveryStepShowsItsPartsCountsFramesAndWritesNoSetting() => With(async stage =>
    {
        var before = JsonConvert.SerializeObject(CoreSettings.Current);
        var players = InlineLoopVideo.LivePlayers;
        var earned = 0;
        void Earned() => earned++;
        FlashOverlay.Displayed += Earned;
        try
        {
            var load = stage.Load();
            Assert.Equal(["video", "effects", "videos", "all"], load.Steps);
            foreach (var step in load.Steps)
            {
                await load.StartAsync(step, CancellationToken.None);
                Assert.True(LocalStressLoad.IsUp);
                Assert.Equal(players + (step is "video" or "effects" ? 1 : 3), InlineLoopVideo.LivePlayers);
                Assert.Equal(step != "video", SpiralOverlay.IsShowing && PinkFilterOverlay.IsShowing);
                Assert.Equal(step == "video" ? 0 : FlashOverlay.MaxConcurrent + 2, FlashOverlay.OnScreen);
                Assert.Equal(step == "all", stage.Reads > 0);
                await Until(() => load.Frames.Drawn > 5, "no frames counted");
                Assert.Equal(before, JsonConvert.SerializeObject(CoreSettings.Current));   // also while it runs: a kill here restores nothing
                load.Stop();
                await Down(players);
            }
            Assert.Equal(before, JsonConvert.SerializeObject(CoreSettings.Current));
            Assert.Equal(0, earned);
        }
        finally { FlashOverlay.Displayed -= Earned; }
    });

    [Theory, InlineData("video"), InlineData("effects"), InlineData("videos"), InlineData("all")]
    public Task PanicTakesEveryStepDown(string step) => With(async stage =>
    {
        var players = InlineLoopVideo.LivePlayers;
        await stage.Load().StartAsync(step, CancellationToken.None);
        PanicSurfaces.StopAll("stress test");
        await Down(players);
        await Task.Delay(300);
        await Down(players);   // nothing comes back
    });

    [Theory, InlineData("video"), InlineData("effects"), InlineData("videos"), InlineData("all")]
    public Task PanicWinsAtEveryMomentOfAStart(string step) => With(async stage =>
    {
        var players = InlineLoopVideo.LivePlayers;
        foreach (var wait in new[] { 0, 1, 30, 100, 200, 400 })
        {
            // A reading that never ends keeps the last step starting.
            var starting = stage.Load(read: async token => { await Task.Delay(Timeout.Infinite, token); return []; }).StartAsync(step, CancellationToken.None);
            if (wait > 0) await Task.Delay(wait);
            PanicSurfaces.StopAll("stress test");
            await Until(() => starting.IsCompleted, "the start did not end");
            await Down(players);
            await Task.Delay(100);
            await Down(players);
        }
    });

    [Fact]
    public Task StopDoesNotWaitForAHangingUiThreadAndPausesTheVideos() => With(async stage =>
    {
        var players = InlineLoopVideo.LivePlayers;
        var load = stage.Load();
        await load.StartAsync("all", CancellationToken.None);
        Assert.True(Task.Run(load.Stop).Wait(TimeSpan.FromSeconds(5)));   // this blocks the UI thread
        load.Stop();
        load.Stop();
        await Down(players);
    });

    [Fact]
    public Task EscapeStopsTheWholeTest() => With(async stage =>
    {
        var players = InlineLoopVideo.LivePlayers;
        var cancels = 0;
        void Escape(Window window) => window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        var other = new Window();   // as the palette and a lock card are
        other.Show();
        try
        {
            using (LocalStressLoad.EscapeEnds(() => cancels++))
            {
                Escape(stage.Host);   // before the first step, or between two
                Assert.Equal(1, cancels);
                foreach (var window in new[] { stage.Host, other })
                {
                    await stage.Load().StartAsync("effects", CancellationToken.None);
                    Escape(window);
                    await Down(players);
                }
                Assert.Equal(3, cancels);
            }
            Escape(stage.Host);
            Assert.Equal(3, cancels);   // the key is the app's again
        }
        finally { other.Close(); }
    });

    [Theory, InlineData(true), InlineData(false)]
    public Task OnePanicPressStopsItAlsoWithALockCardOrThePaletteOpen(bool lockCard) => With(async stage =>
    {
        var (s, players) = (CoreSettings.Current, InlineLoopVideo.LivePlayers);
        var saved = (s.PanicKeyEnabled, s.PanicKey);
        (s.PanicKeyEnabled, s.PanicKey) = (true, "Escape");
        var shell = new MainShellWindow();
        shell.Show();
        try
        {
            await stage.Load().StartAsync("effects", CancellationToken.None);
            if (lockCard) LockCardWindow.ShowOnAllMonitors("good girl", 1, strictMode: true);
            else SettingsPaletteWindow.Toggle(shell);
            Assert.True(lockCard ? LockCardWindow.IsAnyOpen() : SettingsPaletteWindow.IsOpen);
            shell.HandlePanicKeyPress(new DateTime(2026, 1, 1));
            await Down(players);
        }
        finally
        {
            LockCardWindow.ForceCloseAll();
            SettingsPaletteWindow.CloseIfOpen();
            shell.Close();
            (s.PanicKeyEnabled, s.PanicKey) = saved;
        }
    });

    [Fact]
    public void OneStutteringVideoIsNotHiddenByASmoothScreen() =>
        Assert.Equal(new LocalStressFrames(1000, 350), LocalStressLoad.Worst([new(100, 5), new(50, 0), new(50, 0)], [new(6580, 5), new(1050, 350), new(1400, 0)]));

    [Fact]
    public Task WhatTheTestShowsEarnsNoQuestMinutes() => With(async stage =>
    {
        var (minutes, now) = (0.0, TimeSpan.Zero);
        var quest = new OverlayQuestMinutes(m => minutes += m) { Clock = () => now };
        void Minute() { quest.Sample(true); now += TimeSpan.FromMinutes(1); quest.Sample(true); }
        await stage.Load().StartAsync("effects", CancellationToken.None);
        Minute();
        Assert.Equal(0, minutes);
        LocalStressLoad.StopCurrent();
        await Down(InlineLoopVideo.LivePlayers);
        Minute();
        Assert.Equal(1, minutes);
    });

    [Fact]
    public Task TooFewOrBrokenVideosAreHandled() => With(async stage =>
    {
        Assert.Equal(["effects", "all"], stage.Load(videos: 0).Steps);
        Assert.Equal(["video", "effects", "all"], stage.Load(videos: 1).Steps);
        var players = InlineLoopVideo.LivePlayers;
        var broken = Path.Combine(stage.Root, "broken.mp4");
        await File.WriteAllTextAsync(broken, "no video");
        var load = stage.Load(videos: 1, broken: broken);
        await load.StartAsync("video", CancellationToken.None);   // the next one takes its place
        await Until(() => InlineLoopVideo.LivePlayers == players + 1, "the broken one was kept");
        load.Stop();
        await Down(players);
        await Assert.ThrowsAsync<InvalidOperationException>(() => stage.Load(videos: 0, broken: broken).StartAsync("video", CancellationToken.None));
        LocalStressLoad.StopCurrent();
        await Down(players);
    });

    [Theory, InlineData(1 / 60.0, 0), InlineData(1 / 144.0, 0), InlineData(2 / 60.0, 1), InlineData(0.5, 29)]
    public void AGapBetweenFramesCountsAsMissedFrames(double seconds, int missed) => Assert.Equal(missed, SoftwareRender.FrameMeter.Missed(seconds));

    [Fact]
    public void WithoutScreenReadingDuplicateAllStepIsOmitted()
    {
        Assert.Equal(["effects"], new LocalStressLoad([], true, null, () => null).Steps);
        Assert.Equal(["video", "effects"], new LocalStressLoad(["a.mp4"], true, null, () => null).Steps);
        Assert.Equal(["video", "effects", "videos"], new LocalStressLoad(["a.mp4", "b.mp4"], true, null, () => null).Steps);
    }

    [Fact]
    public Task PlayAsyncFailsFastWhenLibVlcIsUnavailable() => With(async stage =>
    {
        var saved = LibVlcAudio.Shared;
        LibVlcAudio.Shared = null;
        try
        {
            var clock = Stopwatch.StartNew();
            await Assert.ThrowsAsync<InvalidOperationException>(() => stage.Load(videos: 3).StartAsync("video", CancellationToken.None));
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"took {clock.Elapsed}");
        }
        finally
        {
            LibVlcAudio.Shared = saved;
            LocalStressLoad.StopCurrent();
            await Down(InlineLoopVideo.LivePlayers);
        }
    });

    [Fact]
    public void SyncDirectorySucceedsOnLinuxDirectory()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-fsync-").FullName;
        try { LocalAiHead.SyncDirectory(dir); }
        finally { Directory.Delete(dir, true); }
    }
}
