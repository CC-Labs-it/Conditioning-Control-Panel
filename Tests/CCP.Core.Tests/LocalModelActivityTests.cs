using System;
using System.Linq;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.LocalLlm;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace CCP.Core.Tests;

public sealed class LocalModelActivityTests
{
    private readonly FakeTimeProvider _time = new();
    private readonly LocalModelActivity _activity;
    private int _changes;

    public LocalModelActivityTests()
    {
        _activity = new LocalModelActivity(_time);
        _activity.Changed += () => _changes++;
    }

    [Fact]
    public void OverlappingRepliesCountAsOnePauseAndDisposeCountsOnce()
    {
        var first = _activity.Begin();
        var second = _activity.Begin();
        Assert.True(_activity.IsWriting);
        first.Dispose(); first.Dispose();
        Assert.True(_activity.IsWriting);
        Assert.Equal(1, _changes);
        second.Dispose();
        Assert.False(_activity.IsWriting);
        Assert.Equal(2, _changes);
    }

    [Fact]
    public void AStuckReplyEndsAtTheLimitAndCannotTouchTheNextPause()
    {
        var stuck = _activity.Begin();
        _time.Advance(LocalModelActivity.MaxPause - TimeSpan.FromSeconds(1));
        var late = _activity.Begin();   // an overlapping reply does not extend the limit
        Assert.True(_activity.IsWriting);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.False(_activity.IsWriting);
        Assert.Equal(2, _changes);

        using var next = _activity.Begin();
        stuck.Dispose(); late.Dispose();
        Assert.True(_activity.IsWriting);
        Assert.Equal(3, _changes);
    }

    [Fact]
    public void EachPauseGetsItsOwnFullLimit()
    {
        _activity.Begin().Dispose();
        _time.Advance(TimeSpan.FromSeconds(90));
        using var next = _activity.Begin();
        _time.Advance(TimeSpan.FromSeconds(90));   // the first pause's limit has passed, this one's has not
        Assert.True(_activity.IsWriting);
        _time.Advance(TimeSpan.FromSeconds(30));
        Assert.False(_activity.IsWriting);
    }

    [Fact]
    public void AFailingListenerDoesNotBreakTheReply()
    {
        _activity.Changed += () => throw new InvalidOperationException();
        _activity.Begin().Dispose();
        Assert.False(_activity.IsWriting);
        Assert.Equal(2, _changes);
    }

    [Fact]
    public async Task ParallelRepliesAlwaysEndIdle()
    {
        using (_activity.Begin())
        {
            await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
            {
                for (var i = 0; i < 500; i++) { using var s = _activity.Begin(); Assert.True(_activity.IsWriting); }
            })));
            Assert.True(_activity.IsWriting);
            Assert.Equal(1, _changes);
        }
        Assert.False(_activity.IsWriting);
    }
}
