using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>ccp-bugs #1777: Bubble Count's clip and the Rain cascade's pictures reach the Media Log.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class MediaLogSurfacesTests
{
    private const string TinyGif =
        "R0lGODlhBAAEAIEAAP8AAAAAAAAAAAAAACH/C05FVFNDQVBFMi4wAwEAAAAh+QQAAwAAACwAAAAABAAEAAAICQABCBxIsCCAgAAh+QQBAwABACwAAAAABAAEAIEA/wAAAAAAAAAAAAAICQABCBxIsCCAgAAh+QQBAwABACwAAAAABAAEAIEAAP8AAAAAAAAAAAAICQABCBxIsCCAgAA7";

    private static void EnsureApp()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    /// <summary>The clip is recorded once, when it starts playing, however often the player reports playing
    /// (a resume after a pause, the browser page's "playing" message).</summary>
    [Fact]
    public Task BubbleCountRecordsItsClipOnceWhenItStartsPlaying() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var w = new BubbleCountWindow("C:/clips/count-me.mp4", BubbleCountScheduler.Difficulty.Easy, false, _ => { });
        try
        {
            var recorded = new List<string>();
            w.RecordClip = recorded.Add;
            Assert.Empty(recorded);   // building the window records nothing
            w.MarkWatchPlaying();
            w.MarkWatchPlaying();
            Assert.Equal(new[] { "C:/clips/count-me.mp4" }, recorded);
        }
        finally { BubbleCountWindow.ForceCloseAll(); }
        return Task.CompletedTask;
    });

    [Fact]
    public void ACascadeLogsLocalPicksByPathAndOnlinePicksByPosterWhenTheUrlIsGone()
    {
        var rows = ChaosGifCascadeOverlay.MediaLogPaths(new[] { "/pics/a.gif", "\0/cache/poster.jpg\0/cache/clip.mp4", "\0/cache/still.jpg" });
        Assert.Equal(new[] { "/pics/a.gif", "/cache/poster.jpg", "/cache/still.jpg" }, rows);
    }

    [Fact]
    public async Task ACascadeRecordsTheBatchItRains()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-rain-medialog-").FullName;
        var gif = Path.Combine(dir, "rain.gif");
        File.WriteAllBytes(gif, Convert.FromBase64String(TinyGif));
        try
        {
            await AvaloniaTestDispatcher.RunAsync(() =>
            {
                EnsureApp();
                var oldSkip = ChaosGifCascadeOverlay.SkipPlatformChecksForTests;
                var oldFlashSkip = ChaosFlashOverlay.SkipPlatformChecksForTests;
                var oldManual = ChaosGifCascadeOverlay.ManualFramesForTests;
                var oldRecord = ChaosGifCascadeOverlay.RecordPicks;
                var recorded = new List<string>();
                try
                {
                    ChaosGifCascadeOverlay.CloseActive();
                    ChaosGifCascadeOverlay.SkipPlatformChecksForTests = true;
                    ChaosFlashOverlay.SkipPlatformChecksForTests = true;
                    ChaosGifCascadeOverlay.ManualFramesForTests = true;
                    ChaosGifCascadeOverlay.RecordPicks = picks => recorded.AddRange(picks);
                    ChaosGifCascadeOverlay.ShowWithFiles(new List<string>(), 2, 10, 100, 1, 1, 1);
                    Assert.Empty(recorded);   // nothing rains, nothing is logged
                    ChaosGifCascadeOverlay.ShowWithFiles(new List<string> { gif }, 2, 10, 100, 1, 1, 1);
                    Assert.Equal(new[] { gif }, recorded);
                }
                finally
                {
                    ChaosGifCascadeOverlay.CloseActive();
                    Dispatcher.UIThread.RunJobs();
                    ChaosGifCascadeOverlay.RecordPicks = oldRecord;
                    ChaosGifCascadeOverlay.SkipPlatformChecksForTests = oldSkip;
                    ChaosFlashOverlay.SkipPlatformChecksForTests = oldFlashSkip;
                    ChaosGifCascadeOverlay.ManualFramesForTests = oldManual;
                }
                return Task.CompletedTask;
            });
        }
        finally { Directory.Delete(dir, true); }
    }
}
