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
using T = ConditioningControlPanel.Services.InteractionQueueCoordinator.InteractionType;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The head's seat on the ONE shared interaction queue (CCP.Core InteractionQueueCoordinator.Shared), against WPF
/// Services/UI/InteractionQueueService.cs and its callers: every lock-card source waits in it, a plain dismiss lets the
/// next item start, and every stop path empties it before the cards close (panic, engine stop, remote stop).
/// </summary>
public sealed class InteractionQueueHeadTests
{
    private static InteractionQueueCoordinator Queue => InteractionQueueCoordinator.Shared;

    private static void Setup()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        LockCardWindow.SeedInteractionQueue();
    }

    private static void Card(string phrase) => LockCardWindow.ShowOnAllMonitors(phrase, 1, strictMode: false, isTest: true);

    [Fact]
    public Task TheHeadProbeNamesWhatHoldsTheScreen() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        try
        {
            Assert.Null(Queue.CurrentInteraction);
            Assert.True(Queue.CanStart);
            Card("first");
            Assert.Equal(T.LockCard, Queue.CurrentInteraction);
            Assert.Equal("LockCard", LockCardWindow.CurrentInteraction);
            Assert.True(LockCardWindow.InteractionBusy);
            LockCardWindow.ForceCloseAll();
            LockCardWindow.BeginWebVideoTakeover();
            Assert.Equal(T.WebVideo, Queue.CurrentInteraction);
            LockCardWindow.ForceResetQueue();   // WPF ForceReset frees the slot: the web claim goes
            Assert.Null(Queue.CurrentInteraction);
        }
        finally { LockCardWindow.ForceCloseAll(); LockCardWindow.ForceResetQueue(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task EveryCardSourceWaitsBehindAnOpenCard_AndAPlainDismissStartsIt() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var s = CoreSettings.Current;
        var saved = s.LockCardPhrases;
        var leash = new ConditioningControlPanel.Avalonia.Platform.LeashTaskHost();
        try
        {
            s.LockCardPhrases = new Dictionary<string, bool> { ["GOOD GIRL"] = true };
            Card("first");
            // WPF AppLeashTaskHost.cs:94 -> LockCardService.ShowLockCard: the leash card queues, it never stacks.
            Assert.True(((ConditioningControlPanel.Services.Leash.ILeashTaskHost)leash).ShowLockCard());
            Assert.Equal(T.LockCard, Queue.FirstQueued);
            Assert.Equal("first", LockCardWindow.Primary!.PhraseShown);

            // WPF LockCardWindow.DismissAll (:1256-1285): a dismiss completes the card and the waiting one starts.
            LockCardWindow.ForceCloseAll();
            Dispatcher.UIThread.RunJobs();
            Assert.True(LockCardWindow.IsAnyOpen());
            Assert.Equal("GOOD GIRL", LockCardWindow.Primary!.PhraseShown);
            Assert.False(LockCardWindow.Primary!.IsStrict);
            Assert.Equal(0, Queue.QueuedCount);
        }
        finally
        {
            leash.Dispose();
            LockCardWindow.ForceCloseAll(); LockCardWindow.ForceResetQueue();
            s.LockCardPhrases = saved;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task PanicEmptiesTheQueue_AndNothingWaitingStartsAfterIt() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        try
        {
            Card("first");
            Assert.True(LockCardWindow.RequestCard(() => Card("second")));
            Assert.True(LockCardWindow.DeferQuiz(() => throw new InvalidOperationException("a quiz after panic")));
            Assert.Equal(2, Queue.QueuedCount);
            // WPF MainWindow.xaml.cs:2178 Step("interaction queue", ForceReset) closes the pass.
            PanicSurfaces.StopAll("interaction-queue-test");
            Dispatcher.UIThread.RunJobs();
            LockCardWindow.RetryPendingCard();
            Assert.Equal(0, Queue.QueuedCount);
            Assert.False(LockCardWindow.IsAnyOpen());
            Assert.False(PopQuizWindow.IsAnyOpen());
        }
        finally { LockCardWindow.ForceCloseAll(); LockCardWindow.ForceResetQueue(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task EngineStopResetsTheQueueBeforeTheCardsClose() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        try
        {
            Card("first");
            Assert.True(LockCardWindow.RequestCard(() => Card("second")));
            Assert.Equal(1, Queue.QueuedCount);
            // WPF StartStop.cs:547-553: ForceReset, then the cards close.
            CoreEngine.Stop();
            LockCardWindow.ForceCloseAll();
            Dispatcher.UIThread.RunJobs();
            LockCardWindow.RetryPendingCard();
            Assert.Equal(0, Queue.QueuedCount);
            Assert.False(LockCardWindow.IsAnyOpen());
        }
        finally { LockCardWindow.ForceCloseAll(); LockCardWindow.ForceResetQueue(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task RemoteStopResetsTheQueueBeforeTheCardsClose() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var closeAll = CoreLockCard.CloseAllHandler;
        try
        {
            CoreLockCard.CloseAllHandler = LockCardWindow.ForceCloseAll;
            Card("first");
            Assert.True(LockCardWindow.RequestCard(() => Card("second")));
            // WPF RemoteControlService.cs:1013-1020.
            RemoteCommands.StopEffects(force: false);
            Dispatcher.UIThread.RunJobs();
            LockCardWindow.RetryPendingCard();
            Assert.Equal(0, Queue.QueuedCount);
            Assert.False(LockCardWindow.IsAnyOpen());
        }
        finally
        {
            CoreLockCard.CloseAllHandler = closeAll;
            LockCardWindow.ForceCloseAll(); LockCardWindow.ForceResetQueue();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task ACardDueDuringABubbleCountGameWaitsForTheGame() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var old = CoreEngine.BubbleCount;
        var bubbles = new BubbleCountScheduler(new GameHost());
        try
        {
            CoreEngine.BubbleCount = bubbles;
            bubbles.Trigger(forceTest: true);
            // The first request waits for the library scan on a worker; the round itself starts after it.
            var wait = System.Diagnostics.Stopwatch.StartNew();
            while ((bubbles.LibraryBuffer?.HasPending == true || !bubbles.IsBusy) && wait.ElapsedMilliseconds < 5000)
            { Dispatcher.UIThread.RunJobs(); System.Threading.Thread.Sleep(5); }
            Assert.True(bubbles.IsBusy);
            Assert.Equal(T.BubbleCount, Queue.CurrentInteraction);
            Assert.True(LockCardWindow.RequestCard(() => Card("after the game")));
            Assert.True(LockCardWindow.DeferQuiz(() => { }));
            Assert.False(LockCardWindow.IsAnyOpen());
            bubbles.ForceCleanup();   // the round ends: InteractionEnded -> Complete(BubbleCount)
            Dispatcher.UIThread.RunJobs();
            Assert.True(LockCardWindow.IsAnyOpen());   // first in, first out
            Assert.Equal(T.PopQuiz, Queue.FirstQueued);
        }
        finally
        {
            bubbles.ForceCleanup();
            CoreEngine.BubbleCount = old;
            LockCardWindow.ForceCloseAll(); LockCardWindow.ForceResetQueue();
        }
        return Task.CompletedTask;
    });

    private sealed class GameHost : IBubbleCountHost
    {
        public void Show(string path, int difficulty, bool strict, Action<bool> onComplete) { }
        public void ShowMessage(string text, int ms, Action then) { }
        public void CloseAll() { }
        public double LastVideoDurationSeconds => 30;
        public void InteractionEnded() => InteractionQueueCoordinator.Shared.Complete(T.BubbleCount);
    }
}
