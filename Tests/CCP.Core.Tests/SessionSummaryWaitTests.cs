using System;
using System.Threading.Tasks;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Core.Tests;

public sealed class SessionSummaryWaitTests
{
    // WPF MainWindow/MainWindow.Presets.cs:1767-1789.
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(14, 14)]
    [InlineData(15, 15)]
    [InlineData(100, 15)]
    public async Task PollsEvery200msUntilVideoFinishesOrThreeSeconds(int finishesAt, int expected)
    {
        int retries = 0;
        await SessionSummaryPresentation.WaitForVideoAsync(() => retries < finishesAt, () => false, interval =>
        {
            Assert.Equal(TimeSpan.FromMilliseconds(200), interval);
            retries++;
            return Task.CompletedTask;
        }, () => false);
        Assert.Equal(expected, retries);
        Assert.Equal(finishesAt > 15 ? SessionSummaryPresentation.Mode.Passive : SessionSummaryPresentation.Mode.Modal,
            SessionSummaryPresentation.Decide(retries < finishesAt, false, false, false));
    }

    // WPF MainWindow/MainWindow.Presets.cs:1777-1779: while a CloseAll is in flight the wait runs on to 50 tries
    // (about 10 s); once the teardown flag clears the soft cap of 15 applies again.
    [Theory]
    [InlineData(100, 50)]
    [InlineData(30, 30)]
    [InlineData(49, 49)]
    [InlineData(50, 50)]
    public async Task ATeardownInFlightWaitsUpToFiftyTries(int cleaningUntil, int expected)
    {
        int retries = 0;
        await SessionSummaryPresentation.WaitForVideoAsync(() => retries < cleaningUntil, () => retries < cleaningUntil, _ =>
        {
            retries++;
            return Task.CompletedTask;
        }, () => false);
        Assert.Equal(expected, retries);
    }

    // A teardown that ends at try 20 while a clip still plays: the soft cap is already spent, so no more waiting.
    [Fact]
    public async Task TheSoftCapReturnsOnceTheTeardownEndsPastFifteen()
    {
        int retries = 0;
        await SessionSummaryPresentation.WaitForVideoAsync(() => true, () => retries < 20, _ =>
        {
            retries++;
            return Task.CompletedTask;
        }, () => false);
        Assert.Equal(20, retries);
    }

    [Theory]
    [InlineData(false, false, 0, false)]
    [InlineData(true, false, 14, true)]
    [InlineData(true, false, 15, false)]
    [InlineData(true, true, 15, true)]
    [InlineData(true, true, 49, true)]
    [InlineData(true, true, 50, false)]
    [InlineData(false, true, 0, true)]
    public void KeepWaitingIsWpfsRule(bool busy, bool cleaning, int attempt, bool expected)
        => Assert.Equal(expected, SessionSummaryPresentation.KeepWaiting(busy, cleaning, attempt));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DoesNotOpenWhileWaitingAndStopsOnCompletionOrWindowClose(bool closeWindow)
    {
        bool playing = true, closed = false;
        int retries = 0;
        var tick = new TaskCompletionSource();
        var waiting = SessionSummaryPresentation.WaitForVideoAsync(() => playing, () => false, _ =>
        {
            retries++;
            return tick.Task;
        }, () => closed);
        Assert.False(waiting.IsCompleted);
        if (closeWindow) closed = true; else playing = false;
        tick.SetResult();
        await waiting;
        Assert.Equal(1, retries);
    }
}
