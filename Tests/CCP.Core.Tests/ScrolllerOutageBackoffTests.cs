using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.Fyp.Online;
using Xunit;

namespace CCP.Core.Tests;

[CollectionDefinition(nameof(ScrolllerOutageBackoffTests), DisableParallelization = true)]
public sealed class ScrolllerOutageBackoffCollection { }

[Collection(nameof(ScrolllerOutageBackoffTests))]
public sealed class ScrolllerOutageBackoffTests : IDisposable
{
    private readonly Func<DateTime> _oldClock;
    private readonly Func<string, CancellationToken, Task<HttpResponseMessage>>? _oldSend;
    private readonly bool _oldSkipGap;
    private DateTime _now = new(2026, 12, 11, 2, 0, 0, DateTimeKind.Utc);

    public ScrolllerOutageBackoffTests()
    {
        _oldClock = ScrolllerSource.UtcNow;
        _oldSend = ScrolllerSource.SendGraphQlOverride;
        _oldSkipGap = ScrolllerSource.SkipMinRequestGapForTests;
        ScrolllerSource.UtcNow = () => _now;
        ScrolllerSource.SkipMinRequestGapForTests = true;
        ScrolllerSource.ResetOutageStateForTests();
    }

    public void Dispose()
    {
        ScrolllerSource.UtcNow = _oldClock;
        ScrolllerSource.SendGraphQlOverride = _oldSend;
        ScrolllerSource.SkipMinRequestGapForTests = _oldSkipGap;
        ScrolllerSource.ResetOutageStateForTests();
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task Repeated522TripsOutageBackoffShortCircuitsCallsAndRecoversOn200()
    {
        int calls = 0;
        bool fail = true;
        ScrolllerSource.SendGraphQlOverride = (_, _) =>
        {
            calls++;
            return Task.FromResult(fail
                ? JsonResponse((HttpStatusCode)522, "error code: 522")
                : JsonResponse(HttpStatusCode.OK, "{\"data\":{\"getSubreddit\":{\"id\":\"1\",\"url\":\"/r/test\",\"title\":\"t\",\"isNsfw\":false,\"videoCount\":5,\"children\":{\"iterator\":null,\"items\":[]}}}}"));
        };

        var src = new ScrolllerSource();
        var ch1 = new FeedChannelState { Name = "sub1" };
        var ch2 = new FeedChannelState { Name = "sub2" };
        var ch3 = new FeedChannelState { Name = "sub3" };

        // 1st failure: grace (no cooldown yet)
        Assert.Null(await src.FetchPageAsync(ch1, FeedMediaKind.Image, CancellationToken.None));
        Assert.Equal(1, calls);
        Assert.Equal(DateTime.MinValue, ScrolllerSource.OutageUntilUtc);

        // 2nd consecutive 522: trips 30s source-wide cooldown
        Assert.Null(await src.FetchPageAsync(ch2, FeedMediaKind.Image, CancellationToken.None));
        Assert.Equal(2, calls);
        Assert.Equal(_now.AddSeconds(30), ScrolllerSource.OutageUntilUtc);

        // While cooling down, other channels fail fast without hitting the network
        _now = _now.AddSeconds(10);
        Assert.Null(await src.FetchPageAsync(ch3, FeedMediaKind.Image, CancellationToken.None));
        Assert.Equal(2, calls);

        // After 30s cooldown expires, one probe goes out; another 522 escalates to 60s
        _now = _now.AddSeconds(21);
        Assert.Null(await src.FetchPageAsync(ch3, FeedMediaKind.Image, CancellationToken.None));
        Assert.Equal(3, calls);
        Assert.Equal(_now.AddSeconds(60), ScrolllerSource.OutageUntilUtc);

        // Recovery after 60s resets outage state completely
        _now = _now.AddSeconds(61);
        fail = false;
        var page = await src.FetchPageAsync(ch1, FeedMediaKind.Image, CancellationToken.None);
        Assert.NotNull(page);
        Assert.Equal(4, calls);
        Assert.Equal(0, ScrolllerSource.ConsecutiveOutageFailures);
        Assert.Equal(DateTime.MinValue, ScrolllerSource.OutageUntilUtc);
    }

    [Fact]
    public async Task CallerCancellationAnd400DoNotTripOutageBackoff()
    {
        int calls = 0;
        ScrolllerSource.SendGraphQlOverride = (_, ct) =>
        {
            calls++;
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
            return Task.FromResult(JsonResponse(HttpStatusCode.BadRequest, "bad query"));
        };

        var src = new ScrolllerSource();
        var ch = new FeedChannelState { Name = "sub1" };

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => src.FetchPageAsync(ch, FeedMediaKind.Image, cts.Token));
        Assert.Equal(0, ScrolllerSource.ConsecutiveOutageFailures);

        Assert.Null(await src.FetchPageAsync(ch, FeedMediaKind.Image, CancellationToken.None));
        Assert.Null(await src.FetchPageAsync(ch, FeedMediaKind.Image, CancellationToken.None));
        Assert.Equal(0, ScrolllerSource.ConsecutiveOutageFailures);
        Assert.Equal(DateTime.MinValue, ScrolllerSource.OutageUntilUtc);
        Assert.Equal(2, calls);

        // HttpClient timeout (TaskCanceledException while caller ct is not cancelled) DOES trip backoff after 2 strikes.
        ScrolllerSource.SendGraphQlOverride = (_, _) => Task.FromException<HttpResponseMessage>(new TaskCanceledException("timeout"));
        Assert.Null(await src.FetchPageAsync(ch, FeedMediaKind.Image, CancellationToken.None));
        Assert.Null(await src.FetchPageAsync(ch, FeedMediaKind.Image, CancellationToken.None));
        Assert.Equal(2, ScrolllerSource.ConsecutiveOutageFailures);
        Assert.Equal(_now.AddSeconds(30), ScrolllerSource.OutageUntilUtc);
    }

    [Fact]
    public async Task DistinctNullSubreddits_TripOutageBackoffWithoutRetiringChannels_AndRecoverOnValidSub()
    {
        int calls = 0;
        bool softBlocked = true;
        ScrolllerSource.SendGraphQlOverride = (_, _) =>
        {
            calls++;
            return Task.FromResult(softBlocked
                ? JsonResponse(HttpStatusCode.OK, "{\"data\":{\"getSubreddit\":null}}")
                : JsonResponse(HttpStatusCode.OK, "{\"data\":{\"getSubreddit\":{\"id\":\"586\",\"url\":\"/r/aww\",\"title\":\"aww\",\"isNsfw\":false,\"videoCount\":10,\"children\":{\"iterator\":null,\"items\":[]}}}}"));
        };

        var src = new ScrolllerSource();
        var ch1 = new FeedChannelState { Name = "theme1" };
        var ch2 = new FeedChannelState { Name = "aww" };
        var ch3 = new FeedChannelState { Name = "theme2" };

        // 1st sub returns null: grace (single strike on ch1, no source-wide backoff yet)
        Assert.Null(await src.FetchPageAsync(ch1, FeedMediaKind.Image, CancellationToken.None));
        Assert.Equal(1, calls);
        Assert.Equal(1, ch1.NullStrikes);
        Assert.False(ch1.Dead);
        Assert.Equal(DateTime.MinValue, ScrolllerSource.OutageUntilUtc);

        // 2nd distinct sub returns null in a row: IP soft-block / null wave -> 30s outage backoff, no Dead strike
        Assert.Null(await src.FetchPageAsync(ch2, FeedMediaKind.Image, CancellationToken.None));
        Assert.Equal(2, calls);
        Assert.Equal(0, ch2.NullStrikes);
        Assert.False(ch2.Dead);
        Assert.Equal(_now.AddSeconds(30), ScrolllerSource.OutageUntilUtc);

        // During cooldown, ch3 short-circuits without hitting Scrolller or burning NullStrikes
        _now = _now.AddSeconds(10);
        Assert.Null(await src.FetchPageAsync(ch3, FeedMediaKind.Image, CancellationToken.None));
        Assert.Equal(2, calls);
        Assert.Equal(0, ch3.NullStrikes);
        Assert.False(ch3.Dead);

        // After 30s, still null escalates to 60s and keeps every channel alive
        _now = _now.AddSeconds(21);
        Assert.Null(await src.FetchPageAsync(ch1, FeedMediaKind.Image, CancellationToken.None));
        Assert.Equal(3, calls);
        Assert.Equal(1, ch1.NullStrikes);
        Assert.False(ch1.Dead);
        Assert.Equal(_now.AddSeconds(60), ScrolllerSource.OutageUntilUtc);

        // Once the soft-block lifts, a valid getSubreddit resets outage and null-wave state
        _now = _now.AddSeconds(61);
        softBlocked = false;
        var page = await src.FetchPageAsync(ch2, FeedMediaKind.Image, CancellationToken.None);
        Assert.NotNull(page);
        Assert.Equal(4, calls);
        Assert.Equal(0, ScrolllerSource.ConsecutiveOutageFailures);
        Assert.Equal(DateTime.MinValue, ScrolllerSource.OutageUntilUtc);
        Assert.False(ch1.Dead);
        Assert.False(ch2.Dead);
        Assert.False(ch3.Dead);
    }

    [Fact]
    public async Task SingleRepeatedNullSubreddit_StillRetiresAsDeadWithoutTrippingOutage()
    {
        int calls = 0;
        ScrolllerSource.SendGraphQlOverride = (_, _) =>
        {
            calls++;
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, "{\"data\":{\"getSubreddit\":null}}"));
        };

        var src = new ScrolllerSource();
        var missing = new FeedChannelState { Name = "not_a_real_sub_12345" };

        Assert.Null(await src.FetchPageAsync(missing, FeedMediaKind.Image, CancellationToken.None));
        Assert.Null(await src.FetchPageAsync(missing, FeedMediaKind.Image, CancellationToken.None));
        var retired = await src.FetchPageAsync(missing, FeedMediaKind.Image, CancellationToken.None);
        Assert.NotNull(retired);
        Assert.True(missing.Dead);
        Assert.Equal(3, calls);
        Assert.Equal(0, ScrolllerSource.ConsecutiveOutageFailures);
        Assert.Equal(DateTime.MinValue, ScrolllerSource.OutageUntilUtc);
    }
}
