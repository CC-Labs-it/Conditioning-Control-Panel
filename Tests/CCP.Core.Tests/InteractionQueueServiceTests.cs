using System;
using System.Collections.Generic;
using ConditioningControlPanel.Services;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using T = ConditioningControlPanel.Services.InteractionQueueCoordinator.InteractionType;

namespace CCP.Core.Tests;

/// <summary>
/// The shared interaction queue (CCP.Core InteractionQueueCoordinator), against WPF Services/UI/InteractionQueueService.cs
/// and its tests (Tests/ConditioningControlPanel.Tests/InteractionQueueTests.cs, LockCardDeferTests.cs). The head reads
/// the slot from the screen, so each test keeps a fake screen: a started trigger puts its type up, "end" takes it down
/// and reports it the way a closing window does (Complete).
/// </summary>
public class InteractionQueueServiceTests
{
    private readonly List<Action> _posted = new();
    private readonly List<string> _ran = new();
    private readonly HashSet<T> _screen = new();

    private InteractionQueueCoordinator New(FakeTimeProvider? clock = null)
    {
        var q = new InteractionQueueCoordinator(_posted.Add, clock);
        q.Holds = _screen.Contains;
        return q;
    }

    private Action Up(T type, string name) => () => { _ran.Add(name); _screen.Add(type); };

    private void End(InteractionQueueCoordinator q, T type) { _screen.Remove(type); q.Complete(type); }

    // Runs one dispatcher turn: only what was posted before the call; posts made while running wait for the next turn.
    private void RunPosted() { var turn = _posted.ToArray(); _posted.RemoveRange(0, turn.Length); foreach (var a in turn) a(); }

    // ── WPF InteractionQueueTests ────────────────────────────────────────────────────────

    [Fact]
    public void Idle_StartsImmediately_AndTakesTheSlot()
    {
        var q = New();
        Assert.True(q.TryStart(T.Video, Up(T.Video, "video")));
        Assert.Equal(new[] { "video" }, _ran);
        Assert.True(q.IsBusy);
        Assert.False(q.CanStart);
        Assert.Equal(T.Video, q.CurrentInteraction);
    }

    [Fact]
    public void Complete_FreesTheSlot_WhenNothingQueued()
    {
        var q = New();
        q.TryStart(T.Video, Up(T.Video, "video"));
        End(q, T.Video);
        Assert.False(q.IsBusy);
        Assert.True(q.CanStart);
        Assert.Null(q.CurrentInteraction);
        Assert.Empty(_posted);
    }

    [Fact]
    public void Busy_WithQueue_QueuesAndReplaysOnComplete()
    {
        var q = New();
        q.TryStart(T.Video, Up(T.Video, "video"));
        Assert.False(q.TryStart(T.LockCard, Up(T.LockCard, "card")));
        Assert.Equal(1, q.QueuedCount);
        Assert.Equal(T.Video, q.CurrentInteraction);
        End(q, T.Video);
        RunPosted();
        Assert.Equal(new[] { "video", "card" }, _ran);
        Assert.Equal(T.LockCard, q.CurrentInteraction);
        Assert.Equal(0, q.QueuedCount);
    }

    [Fact]
    public void DuplicateSuppression_OnePendingPerType_LaterTriggerDropped()
    {
        var q = New();
        q.TryStart(T.Video, Up(T.Video, "video"));
        Assert.False(q.TryStart(T.LockCard, Up(T.LockCard, "first")));
        Assert.False(q.TryStart(T.LockCard, Up(T.LockCard, "second")));
        Assert.Equal(1, q.QueuedCount);
        End(q, T.Video);
        RunPosted();
        Assert.Equal(new[] { "video", "first" }, _ran);
    }

    [Fact]
    public void DistinctTypes_AreNotSuppressed()
    {
        var q = New();
        q.TryStart(T.Video, Up(T.Video, "video"));
        q.TryStart(T.LockCard, () => { });
        q.TryStart(T.BubbleCount, () => { });
        Assert.Equal(2, q.QueuedCount);
    }

    [Fact]
    public void Busy_WithoutQueue_DiscardsInsteadOfQueuing()
    {
        // WPF BrowserMediaService TryStart(WebVideo, queue: false): a refused claim is discarded, never queued.
        var q = New();
        q.TryStart(T.Video, Up(T.Video, "video"));
        Assert.False(q.TryStart(T.WebVideo, Up(T.WebVideo, "web"), queue: false));
        Assert.Equal(0, q.QueuedCount);
        End(q, T.Video);
        RunPosted();
        Assert.Equal(new[] { "video" }, _ran);
        Assert.Null(q.CurrentInteraction);
    }

    [Fact]
    public void ChainedReplays_DequeueOneAtATime_InFifoOrder()
    {
        var q = New();
        q.TryStart(T.BubbleCount, Up(T.BubbleCount, "game"));
        q.TryStart(T.LockCard, Up(T.LockCard, "card"));
        q.TryStart(T.PopQuiz, Up(T.PopQuiz, "quiz"));
        q.TryStart(T.Video, Up(T.Video, "video"));
        Assert.Equal(T.LockCard, q.FirstQueued);

        End(q, T.BubbleCount); RunPosted();
        Assert.Equal(T.LockCard, q.CurrentInteraction);
        Assert.Equal(2, q.QueuedCount);
        End(q, T.LockCard); RunPosted();
        Assert.Equal(T.PopQuiz, q.CurrentInteraction);
        End(q, T.PopQuiz); RunPosted();
        End(q, T.Video); RunPosted();
        Assert.Equal(new[] { "game", "card", "quiz", "video" }, _ran);
        Assert.Equal(0, q.QueuedCount);
    }

    // ── WPF :215-241: never inline ──────────────────────────────────────────────────────

    [Fact]
    public void Complete_NeverRunsTheNextTriggerInline()
    {
        var q = New();
        q.TryStart(T.LockCard, Up(T.LockCard, "card"));
        q.TryStart(T.Video, Up(T.Video, "video"));
        End(q, T.LockCard);   // as from LockCardWindow's close handler
        Assert.Equal(new[] { "card" }, _ran);
        RunPosted();
        Assert.Equal(new[] { "card", "video" }, _ran);
    }

    [Fact]
    public void DefaultScheduler_NeverRunsTheNextTriggerOnTheCallingThread()
    {
        // CoreDispatch.Post runs in place with no head; the default must hop first (WPF :212-236).
        var q = new InteractionQueueCoordinator();
        var screen = new HashSet<T> { T.LockCard };
        q.Holds = t => { lock (screen) return screen.Contains(t); };
        int? ranOn = null;
        using var ran = new System.Threading.ManualResetEventSlim();
        Assert.False(q.TryStart(T.Video, () => { ranOn = Environment.CurrentManagedThreadId; ran.Set(); }));
        lock (screen) screen.Clear();
        q.Complete(T.LockCard);
        ran.Wait(TimeSpan.FromSeconds(5));
        Assert.NotNull(ranOn);
        Assert.NotEqual(Environment.CurrentManagedThreadId, ranOn);
    }

    [Fact]
    public void AnEndNobodyReported_IsPickedUpByThePoll()
    {
        var clock = new FakeTimeProvider();
        var q = New(clock);
        q.TryStart(T.Video, Up(T.Video, "video"));
        q.TryStart(T.LockCard, Up(T.LockCard, "card"));
        _screen.Remove(T.Video);   // the clip closed by a path that never called Complete
        clock.Advance(InteractionQueueCoordinator.Poll);
        RunPosted();
        Assert.Equal(new[] { "video", "card" }, _ran);
    }

    [Fact]
    public void AWaitingItemNeverStartsWhileSomethingStillHoldsTheScreen()
    {
        var clock = new FakeTimeProvider();
        var q = New(clock);
        q.TryStart(T.BubbleCount, Up(T.BubbleCount, "game"));
        q.TryStart(T.Video, Up(T.Video, "video"));
        q.Complete(T.BubbleCount);   // reported, but the game is still up (a mercy card follows)
        RunPosted();
        clock.Advance(InteractionQueueCoordinator.Poll); RunPosted();
        Assert.Equal(new[] { "game" }, _ran);
        End(q, T.BubbleCount); RunPosted();
        Assert.Equal(new[] { "game", "video" }, _ran);
    }

    [Fact]
    public void AnAdmittedTrigger_IsNeverQueuedAgainByItsOwnRecheck()
    {
        // WPF: a dequeued trigger finds CurrentInteraction == itself and proceeds.
        var q = New();
        q.TryStart(T.Video, Up(T.Video, "video"));
        q.TryStart(T.LockCard, () => { Assert.False(q.Defer(T.LockCard, () => _ran.Add("again"))); Up(T.LockCard, "card")(); });
        End(q, T.Video); RunPosted();
        Assert.Equal(new[] { "video", "card" }, _ran);
        Assert.Equal(0, q.QueuedCount);
    }

    [Fact]
    public void ANewRequestWaitsBehindTheQueue_EvenWithTheScreenFree()
    {
        // FIFO: between an end and the posted pump a fresh request never jumps the queue.
        var q = New();
        q.TryStart(T.Video, Up(T.Video, "video"));
        q.TryStart(T.LockCard, Up(T.LockCard, "card"));
        End(q, T.Video);
        Assert.False(q.TryStart(T.PopQuiz, Up(T.PopQuiz, "quiz")));
        RunPosted();
        End(q, T.LockCard); RunPosted();
        Assert.Equal(new[] { "video", "card", "quiz" }, _ran);
    }

    // ── panic and every stop path (WPF ForceReset) ──────────────────────────────────────

    [Fact]
    public void ForceReset_EmptiesTheQueue_FreesTheWebClaim_AndRetiresAPostedPump()
    {
        var q = New();
        var webFreed = 0;
        q.ResetHook = () => { webFreed++; _screen.Remove(T.WebVideo); };
        q.TryStart(T.WebVideo, Up(T.WebVideo, "web"), queue: false);
        q.TryStart(T.LockCard, Up(T.LockCard, "card"));
        q.TryStart(T.Video, Up(T.Video, "video"));
        _screen.Remove(T.WebVideo); q.Complete(T.WebVideo);   // pump posted
        q.ForceReset();                                       // panic lands first
        RunPosted();
        Assert.Equal(new[] { "web" }, _ran);
        Assert.Equal(1, webFreed);
        Assert.Equal(0, q.QueuedCount);
        Assert.True(q.CanStart);
    }

    [Fact]
    public void ClearQueue_KeepsTheHolder_AndRemoveDropsOneType()
    {
        var q = New();
        q.TryStart(T.Video, Up(T.Video, "video"));
        q.TryStart(T.PopQuiz, () => { });
        q.TryStart(T.LockCard, () => { });
        q.Remove(T.PopQuiz);
        Assert.Equal(T.LockCard, q.FirstQueued);
        q.ClearQueue();
        Assert.Equal(0, q.QueuedCount);
        Assert.Equal(T.Video, q.CurrentInteraction);
    }

    [Fact]
    public void RunUnqueued_IsAdmitted_AndMarksAForcedRun()
    {
        var q = New();
        q.TryStart(T.LockCard, Up(T.LockCard, "card"));
        var forced = q.RunUnqueued(() => q.ForcedRun && !q.IsBusy && !q.Defer(T.Video, () => { }));
        Assert.True(forced);
        Assert.False(q.ForcedRun);
        Assert.True(q.IsBusy);
    }

    // ── WPF :38-47, :404-499: the user-paced watch ──────────────────────────────────────

    [Fact]
    public void TestResetKeepsTheOriginalWatchDeadlineWhileDroppingPendingRequests()
    {
        var clock = new FakeTimeProvider();
        var q = New(clock);
        q.ForceCleanup = t => { _ran.Add("cleanup"); End(q, t); };
        q.TryStart(T.LockCard, Up(T.LockCard, "card"));
        q.Began(T.LockCard);
        q.TryStart(T.Video, Up(T.Video, "video"));
        for (var i = 0; i < 5; i++) { clock.Advance(TimeSpan.FromMinutes(5)); RunPosted(); }
        q.ForceReset(keepWatch: true);
        clock.Advance(TimeSpan.FromMinutes(5)); RunPosted(); RunPosted();
        Assert.Equal(new[] { "card", "cleanup" }, _ran);
    }

    [Fact]
    public void LockCardOnScreenRenewsUntil30Minutes_ThenIsForceClosed_AndTheNextStarts()
    {
        var clock = new FakeTimeProvider();
        var q = New(clock);
        q.ForceCleanup = t => { _ran.Add("cleanup " + t); End(q, t); };
        q.TryStart(T.LockCard, Up(T.LockCard, "card"));
        q.Began(T.LockCard);
        q.TryStart(T.Video, Up(T.Video, "video"));
        for (var i = 0; i < 5; i++) { clock.Advance(TimeSpan.FromMinutes(5)); RunPosted(); }
        Assert.Equal(new[] { "card" }, _ran);
        clock.Advance(TimeSpan.FromMinutes(5)); RunPosted();   // 30 min ceiling
        RunPosted();
        Assert.Equal(new[] { "card", "cleanup LockCard", "video" }, _ran);
    }

    [Fact]
    public void ACardThatRefusesToClose_IsWatchedUntil60Minutes_ThenTheWatchLetsGo()
    {
        var clock = new FakeTimeProvider();
        var q = New(clock);
        q.ForceCleanup = _ => _ran.Add("cleanup");
        q.TryStart(T.LockCard, Up(T.LockCard, "card"));
        q.Began(T.LockCard);
        for (var i = 0; i < 6; i++) { clock.Advance(TimeSpan.FromMinutes(5)); RunPosted(); }
        Assert.Equal(new[] { "card", "cleanup" }, _ran);
        for (var i = 0; i < 6; i++) { clock.Advance(TimeSpan.FromMinutes(5)); RunPosted(); }
        Assert.Equal(new[] { "card", "cleanup", "cleanup", "cleanup", "cleanup", "cleanup", "cleanup", "cleanup" }, _ran);
        clock.Advance(TimeSpan.FromHours(2)); RunPosted();
        Assert.Equal(8, _ran.Count);   // past 60 minutes the watch stops
    }

    [Fact]
    public void ACardClosedByThePlayer_EndsTheWatch()
    {
        var clock = new FakeTimeProvider();
        var q = New(clock);
        q.ForceCleanup = _ => _ran.Add("cleanup");
        q.TryStart(T.LockCard, Up(T.LockCard, "card"));
        q.Began(T.LockCard);
        End(q, T.LockCard);
        q.TryStart(T.LockCard, Up(T.LockCard, "card2"));   // a later card, not watched as the old one
        clock.Advance(TimeSpan.FromHours(1)); RunPosted();
        Assert.DoesNotContain("cleanup", _ran);
    }

    [Fact]
    public void PanicDisarmsTheWatch()
    {
        var clock = new FakeTimeProvider();
        var q = New(clock);
        q.ForceCleanup = _ => _ran.Add("cleanup");
        q.TryStart(T.PopQuiz, Up(T.PopQuiz, "quiz"));
        q.Began(T.PopQuiz);
        q.ForceReset();
        clock.Advance(TimeSpan.FromHours(1)); RunPosted();
        Assert.DoesNotContain("cleanup", _ran);
    }

    [Fact]
    public void VideosAndGamesKeepTheirOwnGuards_TheQueueNeverForceClosesThem()
    {
        var clock = new FakeTimeProvider();
        var q = New(clock);
        q.ForceCleanup = _ => _ran.Add("cleanup");
        q.TryStart(T.Video, Up(T.Video, "video"));
        q.Began(T.Video);
        clock.Advance(TimeSpan.FromHours(2)); RunPosted();
        Assert.Equal(new[] { "video" }, _ran);
    }

    // ── WPF LockCardDeferTests (LockCardService.ResolveBlockedCardAction) ────────────────

    [Fact]
    public void BlockedCard_NoCardOpen_Proceeds() =>
        Assert.Equal(LockCardScheduler.BlockedCardAction.Proceed, LockCardScheduler.ResolveBlockedCardAction(false, false, true));

    [Fact]
    public void BlockedCard_NoCardOpen_ProceedsEvenAsAReplay() =>
        Assert.Equal(LockCardScheduler.BlockedCardAction.Proceed, LockCardScheduler.ResolveBlockedCardAction(false, true, true));

    [Fact]
    public void BlockedCard_CardOpen_FirstRequest_DefersToQueue() =>
        Assert.Equal(LockCardScheduler.BlockedCardAction.Defer, LockCardScheduler.ResolveBlockedCardAction(true, false, true));

    [Fact]
    public void BlockedCard_CardOpen_ReplayStillBlocked_DropsAfterOneReDefer() =>
        Assert.Equal(LockCardScheduler.BlockedCardAction.DropAfterReDefer, LockCardScheduler.ResolveBlockedCardAction(true, true, true));

    [Fact]
    public void BlockedCard_ReDeferCap_IgnoresQueuePresence() =>
        Assert.Equal(LockCardScheduler.BlockedCardAction.DropAfterReDefer, LockCardScheduler.ResolveBlockedCardAction(true, true, false));

    [Fact]
    public void BlockedCard_CardOpen_NoQueue_Drops() =>
        Assert.Equal(LockCardScheduler.BlockedCardAction.DropNoQueue, LockCardScheduler.ResolveBlockedCardAction(true, false, false));
}
