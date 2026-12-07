using System;
using System.Collections.Generic;
using ConditioningControlPanel.Services;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using T = ConditioningControlPanel.Services.InteractionQueueCoordinator.InteractionType;

namespace CCP.Core.Tests;

public class InteractionQueueServiceTests
{
    private readonly List<Action> _posted = new();
    private readonly List<string> _ran = new();
    private InteractionQueueCoordinator New() => new(_posted.Add);

    // Runs one dispatcher turn: only what was posted before the call; posts made while running wait for the next turn.
    private void RunPosted() { var turn = _posted.ToArray(); _posted.RemoveRange(0, turn.Length); foreach (var a in turn) a(); }

    [Fact]
    public void QueuedItemsStartInFifoOrderAfterComplete_AndNeverInline()
    {
        var q = New();
        Assert.True(q.TryStart(T.Video, () => _ran.Add("video")));
        Assert.False(q.TryStart(T.LockCard, () => _ran.Add("card")));
        Assert.False(q.TryStart(T.PopQuiz, () => _ran.Add("quiz")));
        Assert.Equal(2, q.QueuedCount);

        q.Complete(T.Video);
        Assert.Equal(T.LockCard, q.CurrentInteraction);
        Assert.Equal(new[] { "video" }, _ran);   // dispatched, not run inside Complete
        RunPosted();
        q.Complete(T.LockCard);
        RunPosted();
        Assert.Equal(new[] { "video", "card", "quiz" }, _ran);
    }

    [Fact]
    public void DefaultScheduler_NeverRunsTheNextTriggerInsideComplete()
    {
        // CoreDispatch.Post runs in place on the UI thread and with no head; the default must not (WPF :212-236).
        var q = new InteractionQueueCoordinator();
        int? ranOn = null;
        using var ran = new System.Threading.ManualResetEventSlim();
        Assert.True(q.TryStart(T.LockCard, () => { }));
        Assert.False(q.TryStart(T.Video, () => { ranOn = Environment.CurrentManagedThreadId; ran.Set(); }));
        q.Complete(T.LockCard);   // as from LockCardWindow's close handler
        ran.Wait(TimeSpan.FromSeconds(5));
        Assert.NotEqual(Environment.CurrentManagedThreadId, ranOn);
        q.ForceReset();
    }

    [Fact]
    public void DuplicatesAreSuppressed_AndDiscardDoesNotQueue()
    {
        var q = New();
        q.TryStart(T.Video, () => { });
        q.TryStart(T.LockCard, () => _ran.Add("first"));
        q.TryStart(T.LockCard, () => _ran.Add("second"));
        q.TryStart(T.PopQuiz, () => { }, queue: false);
        Assert.Equal(1, q.QueuedCount);
        q.Complete(T.Video);
        RunPosted();
        Assert.Equal(new[] { "first" }, _ran);
    }

    [Fact]
    public void CompleteIfCurrentIgnoresOtherTypes()
    {
        var q = New();
        q.TryStart(T.WebVideo, () => { });
        Assert.False(q.CompleteIfCurrent(T.Video));
        Assert.Equal(T.WebVideo, q.CurrentInteraction);
        Assert.True(q.CompleteIfCurrent(T.WebVideo));
        Assert.True(q.CanStart);
    }

    [Fact]
    public void PanicRetiresATriggerDequeuedButNotYetRun()
    {
        var q = New();
        q.TryStart(T.Video, () => { });
        q.TryStart(T.LockCard, () => _ran.Add("card"));
        q.Complete(T.Video);          // card dequeued, trigger waiting on the UI thread
        q.ForceReset();               // panic lands first
        RunPosted();
        Assert.Empty(_ran);
        Assert.True(q.CanStart);
        Assert.Equal(0, q.QueuedCount);
    }
    [Fact]
    public void StuckVideoIsCleanedUpBeforeTheNextQueuedItemStarts()
    {
        var clock = new FakeTimeProvider();
        var q = new InteractionQueueCoordinator(_posted.Add, clock);
        q.ForceCleanup = t => { _ran.Add("cleanup " + t); Assert.Empty(_posted); };
        q.TryStart(T.Video, () => { });
        q.TryStart(T.LockCard, () => _ran.Add("card"));
        clock.Advance(TimeSpan.FromMinutes(5));
        RunPosted();   // stuck tick
        Assert.Equal(T.LockCard, q.CurrentInteraction);
        RunPosted();   // queued trigger
        Assert.Equal(new[] { "cleanup Video", "card" }, _ran);
    }

    [Fact]
    public void ExtendTimeoutForAnotherTypeIsIgnored_AndOwnTypeDelaysRecovery()
    {
        var clock = new FakeTimeProvider();
        var q = new InteractionQueueCoordinator(_posted.Add, clock);
        q.ForceCleanup = t => _ran.Add("cleanup");
        q.TryStart(T.Video, () => { });
        q.ExtendTimeout(3600, T.BubbleCount);
        q.ExtendTimeout(600, T.Video);   // 630 s
        clock.Advance(TimeSpan.FromMinutes(10)); RunPosted();
        Assert.Empty(_ran);
        clock.Advance(TimeSpan.FromSeconds(30)); RunPosted();
        Assert.Equal(new[] { "cleanup" }, _ran);
        Assert.True(q.CanStart);
    }

    [Fact]
    public void LockCardOnScreenRenewsUntil30Minutes_ThenHoldsSlotWhileUiStaysUp()
    {
        var clock = new FakeTimeProvider();
        var q = new InteractionQueueCoordinator(_posted.Add, clock);
        q.UiStillOnScreen = _ => true;
        q.ForceCleanup = _ => _ran.Add("cleanup");
        q.TryStart(T.LockCard, () => { });
        for (var i = 0; i < 5; i++) { clock.Advance(TimeSpan.FromMinutes(5)); RunPosted(); }
        Assert.Empty(_ran);
        clock.Advance(TimeSpan.FromMinutes(5)); RunPosted();   // 30 min ceiling
        Assert.Equal(new[] { "cleanup" }, _ran);
        Assert.Equal(T.LockCard, q.CurrentInteraction);   // card refused to close: slot held
    }

    [Fact]
    public void PanicDuringStuckCleanup_BackstopNeverReleasesTheNewClaim()
    {
        var clock = new FakeTimeProvider();
        var q = new InteractionQueueCoordinator(_posted.Add, clock);
        q.ForceCleanup = _ => { q.ForceReset(); q.TryStart(T.Video, () => _ran.Add("new")); };
        q.TryStart(T.Video, () => { });
        q.TryStart(T.LockCard, () => _ran.Add("card"));
        clock.Advance(TimeSpan.FromMinutes(5)); RunPosted();
        RunPosted();
        Assert.Equal(new[] { "new" }, _ran);
        Assert.Equal(T.Video, q.CurrentInteraction);
        Assert.Equal(0, q.QueuedCount);
    }

    [Fact]
    public void PanicDisarmsTheStuckTimer()
    {
        var clock = new FakeTimeProvider();
        var q = new InteractionQueueCoordinator(_posted.Add, clock);
        q.ForceCleanup = _ => _ran.Add("cleanup");
        q.TryStart(T.Video, () => { });
        clock.Advance(TimeSpan.FromMinutes(4));
        q.ForceReset();
        q.TryStart(T.Video, () => { });
        clock.Advance(TimeSpan.FromMinutes(1)); RunPosted();
        Assert.Empty(_ran);   // the pre-panic timer must not recover the fresh claim
    }
}
