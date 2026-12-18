using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

// The shared queue and scheduler overrides stay installed while the dispatcher timer runs.
[Collection(RunsAloneCollection.Name)]
public sealed class RemoteLockCardQueueTests
{
    private sealed class VideoHost : IMandatoryVideoHost
    {
        public int FloatingLimit => 1; public int FloatingUp => 0;
        public void Show(string path, bool strict) { }
        public double CloseAll() => 0;
        public void ShowMessage(AttentionVerdict verdict, int ms, Action then) => then();
    }

    private sealed class BubbleHost : IBubbleCountHost
    {
        public void Show(string path, int difficulty, bool strict, Action<bool> onComplete) { }
        public void ShowMessage(string text, int ms, Action then) { }
        public void CloseAll() { }
        public double LastVideoDurationSeconds => 0;
        public bool DeferTrigger(Action trigger) => LockCardWindow.DeferBubble(trigger);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false, true)]
    public Task AColdLibraryKeepsItsTurnUntilPlaybackOrReset(bool videoFirst, bool reset, bool cancelChaos = false) =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var saved = (CoreEngine.Video, CoreEngine.BubbleCount, CoreDispatch.PostProvider);
            var flashWasRunning = CoreFlash.IsRunning;
            var video = new MandatoryVideoScheduler(new VideoHost()) { DeferTrigger = LockCardWindow.DeferVideo };
            var bubbles = new BubbleCountScheduler(new BubbleHost());
            var queue = InteractionQueueCoordinator.Shared;
            var buffer = (videoFirst ? video.LibraryBuffer : bubbles.LibraryBuffer)!;
            using var release = new System.Threading.ManualResetEventSlim();
            var posted = new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
            var nextRan = false;
            try
            {
                LockCardWindow.SeedInteractionQueue();
                queue.ForceReset();
                (CoreEngine.Video, CoreEngine.BubbleCount) = (video, bubbles);
                // Simulate an existing card, then request the cold item and another card.
                var holds = queue.Holds!;
                var cardOpen = true;
                queue.Holds = type => type == InteractionQueueCoordinator.InteractionType.LockCard
                    ? cardOpen : holds(type);
                buffer.Warm(() =>
                {
                    release.Wait(TimeSpan.FromSeconds(10));
                    // Stay above the prefetch threshold so no real media scan follows the test pick.
                    return new VideoLibraryBuffer.Snapshot(4, new[] { "/a.mp4", "/b.mp4", "/c.mp4", "/d.mp4" });
                });
                var token = cancelChaos ? video.ClaimChaosVideoToken() : 0;
                if (videoFirst) Assert.True(video.Trigger(chaosToken: token));
                else bubbles.Trigger(forceTest: true);
                Assert.False(buffer.HasPending);
                Assert.Equal(1, queue.QueuedCount);
                Assert.True(queue.Defer(InteractionQueueCoordinator.InteractionType.LockCard, () => nextRan = true));
                cardOpen = false;
                CoreDispatch.PostProvider = action => posted.TrySetResult(action);
                queue.Pump();
                Assert.True(buffer.HasPending);
                queue.Pump();
                Assert.False(nextRan);
                if (cancelChaos)
                {
                    video.CancelChaosVideo(token);
                    Assert.False(buffer.HasPending);
                    queue.Pump();
                    Assert.True(nextRan);
                }
                release.Set();
                var finishScan = await posted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                CoreDispatch.PostProvider = saved.PostProvider;
                if (reset) queue.ForceReset();
                finishScan();
                Assert.False(buffer.HasPending);
                Assert.Equal(!reset && !cancelChaos && videoFirst, video.IsPlaying);
                Assert.Equal(!reset && !videoFirst, bubbles.IsBusy);
                queue.Pump();
                Assert.Equal(cancelChaos, nextRan);
                video.Stop();
                bubbles.ForceCleanup();
                queue.Pump();
                Assert.Equal(!reset, nextRan);
            }
            finally
            {
                release.Set();
                CoreDispatch.PostProvider = saved.PostProvider;
                queue.ForceReset();
                LockCardWindow.SeedInteractionQueue();
                video.Stop();
                bubbles.ForceCleanup();
                if (flashWasRunning) CoreFlash.Start(); else CoreFlash.Stop();
                (CoreEngine.Video, CoreEngine.BubbleCount) = (saved.Video, saved.BubbleCount);
            }
        });

    [Fact]
    public async Task QueueTestRestoresTheFlashScheduler()
    {
        var wasRunning = CoreFlash.IsRunning;
        try
        {
            CoreFlash.Start();
            await RemoteCardWaitsForCardVideoAndBubbleCountAndTeardownDropsIt();
            Assert.True(CoreFlash.IsRunning);
        }
        finally { if (wasRunning) CoreFlash.Start(); else CoreFlash.Stop(); }
    }

    [Fact]
    public Task RemoteCardWaitsForCardVideoAndBubbleCountAndTeardownDropsIt() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var s = CoreSettings.Current;
        var saved = (s.LockCardPhrases, s.LockCardStrict, CoreLockCard.ShowHandler, CoreLockCard.CloseAllHandler,
            CoreEngine.Video, CoreEngine.BubbleCount);
        var flashWasRunning = CoreFlash.IsRunning;
        var video = new MandatoryVideoScheduler(new VideoHost(), library: () => new[] { "/test/clip.mp4" })
            { DeferTrigger = LockCardWindow.DeferVideo };
        var bubbles = new BubbleCountScheduler(new BubbleHost(), library: () => new[] { "/test/clip.mp4" });
        try
        {
            (s.LockCardPhrases, s.LockCardStrict) = (new Dictionary<string, bool> { ["GOOD GIRL"] = true }, false);
            (CoreLockCard.ShowHandler, CoreLockCard.CloseAllHandler) = (LockCardWindow.PostNext, LockCardWindow.ForceCloseAll);
            (CoreEngine.Video, CoreEngine.BubbleCount) = (video, bubbles);
            void RemoteCard() { Assert.Null(RemoteCommands.Execute("trigger_lock_card", null)); Dispatcher.UIThread.RunJobs(); }
            void CloseCard() { Assert.NotNull(LockCardWindow.Primary); LockCardWindow.Primary!.Close(); }

            RemoteCard();
            Assert.True(LockCardWindow.IsAnyOpen());
            RemoteCard(); RemoteCard(); // one pending replay, not one per request
            LockCardWindow.RetryPendingCard();
            Assert.True(LockCardWindow.IsAnyOpen());
            CloseCard();
            LockCardWindow.RetryPendingCard();
            Assert.True(LockCardWindow.IsAnyOpen());
            CloseCard();
            LockCardWindow.RetryPendingCard();
            Assert.False(LockCardWindow.IsAnyOpen());

            Assert.True(video.Trigger(path: "/test/clip.mp4"));
            RemoteCard();
            LockCardWindow.RetryPendingCard();
            Assert.False(LockCardWindow.IsAnyOpen());
            video.Stop();
            await Task.Delay(1500); // the real dispatcher timer replays after the video ends
            Dispatcher.UIThread.RunJobs();
            Assert.True(LockCardWindow.IsAnyOpen());
            CloseCard();

            bubbles.Trigger(forceTest: true);
            Assert.True(bubbles.IsBusy);
            RemoteCard();
            LockCardWindow.RetryPendingCard();
            Assert.False(LockCardWindow.IsAnyOpen());
            bubbles.ForceCleanup();
            LockCardWindow.RetryPendingCard();
            Assert.True(LockCardWindow.IsAnyOpen());
            CloseCard();

            // Video then card wait behind a card and replay in request order.
            RemoteCard();
            Assert.Null(RemoteCommands.Execute("trigger_video", null));
            RemoteCard();
            Assert.False(video.IsPlaying);
            CloseCard();
            LockCardWindow.RetryPendingCard();
            Assert.True(video.IsPlaying);
            Assert.False(LockCardWindow.IsAnyOpen());
            video.Stop();
            LockCardWindow.RetryPendingCard();
            Assert.True(LockCardWindow.IsAnyOpen());
            CloseCard();

            // Card then video wait behind a video, preserving the reverse order too.
            Assert.True(video.Trigger(path: "/test/clip.mp4"));
            RemoteCard();
            Assert.Null(RemoteCommands.Execute("trigger_video", null));
            video.Stop();
            LockCardWindow.RetryPendingCard();
            Assert.True(LockCardWindow.IsAnyOpen());
            Assert.False(video.IsPlaying);
            CloseCard();
            LockCardWindow.RetryPendingCard();
            Assert.True(video.IsPlaying);
            video.Stop();

            // Bubble count and video share that same pending order.
            RemoteCard();
            bubbles.Trigger(forceTest: true);
            Assert.Null(RemoteCommands.Execute("trigger_video", null));
            Assert.False(bubbles.IsBusy);
            CloseCard();
            LockCardWindow.RetryPendingCard();
            Assert.True(bubbles.IsBusy);
            Assert.False(video.IsPlaying);
            bubbles.ForceCleanup();
            LockCardWindow.RetryPendingCard();
            Assert.True(video.IsPlaying);
            video.Stop();

            // WPF LockCardWindow.DismissAll (:1256-1285): a plain dismiss completes the card, so the waiting video starts.
            RemoteCard();
            Assert.Null(RemoteCommands.Execute("trigger_video", null));
            CoreLockCard.CloseAll();
            LockCardWindow.RetryPendingCard();
            Assert.True(video.IsPlaying);
            video.Stop();

            // WPF RemoteControlService :1013-1020 (RemoteCommands.StopEffects): the teardown resets the queue BEFORE
            // the cards close, so nothing waiting starts afterwards.
            RemoteCard();
            Assert.Null(RemoteCommands.Execute("trigger_video", null));
            InteractionQueueCoordinator.Shared.ForceReset();
            CoreLockCard.CloseAll();
            LockCardWindow.RetryPendingCard();
            Dispatcher.UIThread.RunJobs();
            Assert.False(video.IsPlaying);

            Assert.True(video.Trigger(path: "/test/clip.mp4"));
            RemoteCard();
            InteractionQueueCoordinator.Shared.ForceReset();
            CoreLockCard.CloseAll();
            video.Stop();
            LockCardWindow.RetryPendingCard();
            Dispatcher.UIThread.RunJobs();
            Assert.False(LockCardWindow.IsAnyOpen());
        }
        finally
        {
            InteractionQueueCoordinator.Shared.ForceReset();
            LockCardWindow.ForceCloseAll();
            video.Stop();
            bubbles.ForceCleanup();
            if (flashWasRunning) CoreFlash.Start(); else CoreFlash.Stop();
            (s.LockCardPhrases, s.LockCardStrict, CoreLockCard.ShowHandler, CoreLockCard.CloseAllHandler,
                CoreEngine.Video, CoreEngine.BubbleCount) = saved;
        }
    });
}
