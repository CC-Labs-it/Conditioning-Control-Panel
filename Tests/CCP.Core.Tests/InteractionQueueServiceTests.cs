using System;
using System.Collections.Generic;
using ConditioningControlPanel.Services;
using Xunit;
using T = ConditioningControlPanel.Services.InteractionQueueCoordinator.InteractionType;

namespace CCP.Core.Tests;

public class InteractionQueueServiceTests
{
    private readonly List<Action> _posted = new();
    private readonly List<string> _ran = new();
    private InteractionQueueCoordinator New() => new(_posted.Add);

    private void RunPosted() { foreach (var a in _posted.ToArray()) a(); _posted.Clear(); }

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
    public void PanicDuringRecoveryDropsQueuedInteraction()
    {
        var q = New();
        q.TryStart(T.Video, () => { });
        q.TryStart(T.LockCard, () => _ran.Add("card"));
        q.RecoverStuck(_ => { q.ForceReset(); q.TryStart(T.Video, () => _ran.Add("new")); }, _ => false);
        RunPosted();
        Assert.Equal(new[] { "new" }, _ran);
        Assert.Equal(T.Video, q.CurrentInteraction);
        Assert.Equal(0, q.QueuedCount);
    }

    [Fact]
    public void RecoveryWaitsForCleanupAndRetainsVisibleSlot()
    {
        var q = New();
        q.TryStart(T.Video, () => { });
        q.TryStart(T.LockCard, () => _ran.Add("card"));
        q.RecoverStuck(_ => { q.Complete(T.Video); Assert.Empty(_posted); }, _ => true);
        Assert.Equal(T.Video, q.CurrentInteraction);
        Assert.Empty(_posted);
        q.RecoverStuck(_ => Assert.Empty(_posted), _ => false);
        RunPosted();
        Assert.Equal(new[] { "card" }, _ran);
    }

}
