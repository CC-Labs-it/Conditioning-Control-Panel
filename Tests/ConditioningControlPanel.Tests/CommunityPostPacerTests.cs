using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ConditioningControlPanel.Services;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// Community posts (achievement unlocks, level-ups) wait their turn instead of being lost.
///
/// <para>The bug this pins: the server lets one account post once every 10 s and the app fired
/// every post at once, so when unlocks landed together (level 10 = the level post plus Plastic
/// Initiation) all but the first got a 429 and were dropped into the player's log. A new player
/// reported "my achievements don't show in the Discord" with sharing switched on (2026-12-09).</para>
/// </summary>
public class CommunityPostPacerTests
{
    private sealed class FakeClock
    {
        public DateTime Now = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
        public readonly List<TimeSpan> Waits = new();
        public Task Delay(TimeSpan t) { Waits.Add(t); Now += t; return Task.CompletedTask; }
    }

    private static (CommunityPostPacer pacer, FakeClock clock) Make()
    {
        var clock = new FakeClock();
        return (new CommunityPostPacer(() => clock.Now, clock.Delay), clock);
    }

    private static Func<Task<CommunityPostPacer.Outcome>> Answers(params CommunityPostPacer.Outcome[] answers)
    {
        var i = 0;
        return () => Task.FromResult(answers[Math.Min(i++, answers.Length - 1)]);
    }

    private static readonly CommunityPostPacer.Outcome Ok = new(true, 200, null);

    [Fact]
    public async Task TheFirstPostGoesAtOnce()
    {
        var (pacer, clock) = Make();
        Assert.True(await pacer.RunAsync(Answers(Ok)));
        Assert.Empty(clock.Waits);
    }

    [Fact]
    public async Task TwoPostsTogetherBothGoOutAGapApart()
    {
        var (pacer, clock) = Make();
        var sentAt = new List<DateTime>();
        Task<CommunityPostPacer.Outcome> Send() { sentAt.Add(clock.Now); return Task.FromResult(Ok); }

        var results = await Task.WhenAll(pacer.RunAsync(Send), pacer.RunAsync(Send));

        Assert.All(results, Assert.True);
        Assert.Equal(2, sentAt.Count);
        Assert.True(sentAt[1] - sentAt[0] >= CommunityPostPacer.Gap);
        Assert.True(CommunityPostPacer.Gap > TimeSpan.FromSeconds(10), "the gap must clear the server's 10 s window");
    }

    [Fact]
    public async Task A429IsWaitedOutAndTriedAgain()
    {
        var (pacer, clock) = Make();
        var ok = await pacer.RunAsync(Answers(new(false, 429, 10), Ok));
        Assert.True(ok);
        Assert.Single(clock.Waits);
        Assert.True(clock.Waits[0] > TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task TheGlobalLimitsLongerRetryAfterIsHonoured()
    {
        var (pacer, clock) = Make();
        Assert.True(await pacer.RunAsync(Answers(new(false, 429, 60), Ok)));
        Assert.True(clock.Waits.Single() >= TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task AnAbsurdRetryAfterIsCapped()
    {
        var (pacer, clock) = Make();
        Assert.True(await pacer.RunAsync(Answers(new(false, 429, 100000), Ok)));
        Assert.True(clock.Waits.Single() <= CommunityPostPacer.MaxRetryAfter + TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task A429ThatNeverClearsGivesUpAfterTheRetries()
    {
        var (pacer, _) = Make();
        var calls = 0;
        Task<CommunityPostPacer.Outcome> Send() { calls++; return Task.FromResult(new CommunityPostPacer.Outcome(false, 429, 10)); }
        Assert.False(await pacer.RunAsync(Send));
        Assert.Equal(CommunityPostPacer.MaxRetries + 1, calls);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(404)]
    [InlineData(502)]
    public async Task OtherRefusalsAreNotRetried(int status)
    {
        var (pacer, _) = Make();
        var calls = 0;
        Task<CommunityPostPacer.Outcome> Send() { calls++; return Task.FromResult(new CommunityPostPacer.Outcome(false, status, null)); }
        Assert.False(await pacer.RunAsync(Send));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task AThrowingSendStillLetsTheNextPostThroughAfterTheGap()
    {
        var (pacer, clock) = Make();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            pacer.RunAsync(() => throw new InvalidOperationException("network")));
        Assert.True(await pacer.RunAsync(Answers(Ok)));
        Assert.Equal(CommunityPostPacer.Gap, clock.Waits.Single());
    }

    [Fact]
    public async Task ABurstPastTheQueueCapIsRefusedNotQueuedForMinutes()
    {
        var (pacer, _) = Make();
        var release = new TaskCompletionSource<CommunityPostPacer.Outcome>();
        var first = pacer.RunAsync(() => release.Task);
        var queued = Enumerable.Range(0, CommunityPostPacer.MaxWaiting - 1)
            .Select(_ => pacer.RunAsync(Answers(Ok))).ToList();

        Assert.False(await pacer.RunAsync(Answers(Ok)));

        release.SetResult(Ok);
        Assert.True(await first);
        Assert.All(await Task.WhenAll(queued), Assert.True);
    }

    [Theory]
    [InlineData("{\"error\":\"Webhook cooldown active\",\"retry_after\":10}", 10)]
    [InlineData("{\"error\":\"Community webhook rate limit reached\",\"retry_after\":60}", 60)]
    [InlineData("{\"retry_after\":2.5}", 3)]
    [InlineData("{\"error\":\"x\"}", null)]
    [InlineData("{\"retry_after\":\"10\"}", null)]
    [InlineData("not json", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void RetryAfterIsReadFromTheServersAnswer(string? body, int? expected)
        => Assert.Equal(expected, DiscordService.ReadRetryAfterSeconds(body));
}
