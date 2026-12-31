using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.Fyp.Online;
using ConditioningControlPanel.Services.GoonGame;
using Newtonsoft.Json.Linq;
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

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task TcRetriesPicturesAfterEmptyResultsAndKeepsAnyClips(bool clips, bool nullSub)
    {
        var oldMaterialize = GoonOnlineMedia.Materialize;
        var oldRelease = GoonOnlineMedia.ReleaseTempFile;
        var done = new TaskCompletionSource<GoonOnlineMedia.Snapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        int pictures = 0, gifs = 0;
        bool recovered = false;
        ScrolllerSource.SendGraphQlOverride = (payload, _) =>
        {
            bool picture = (string?)JObject.Parse(payload)["variables"]?["filter"] == "PICTURE";
            if (picture) Interlocked.Increment(ref pictures); else Interlocked.Increment(ref gifs);
            var items = new JArray();
            if (picture ? recovered : clips)
            {
                var file = picture ? "photo.jpg" : "clip.webm";
                items.Add(new JObject
                {
                    ["id"] = picture ? 1 : 2,
                    ["mediaSources"] = new JArray(new JObject
                    {
                        ["url"] = "https://images.scrolller.com/" + file, ["width"] = 480, ["height"] = 480
                    })
                });
            }
            var sub = new JObject { ["children"] = new JObject { ["items"] = items } };
            var body = new JObject { ["data"] = new JObject { ["getSubreddit"] = nullSub && !recovered ? null : sub } };
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, body.ToString()));
        };
        try
        {
            GoonOnlineMedia.Materialize = (url, _) => Task.FromResult<string?>(System.IO.Path.Combine(
                ConditioningControlPanel.CorePaths.EffectiveAssets, ".temp", System.IO.Path.GetFileName(url)));
            GoonOnlineMedia.ReleaseTempFile = _ => { };
            using var pool = GoonOnlineMedia.ForGame("tc", s =>
            {
                if (s.State != "loading") done.TrySetResult(s);
            });
            var subs = new[] { "tcphotos" };
            pool.Start(subs);
            var first = await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Empty(first.Images);
            Assert.Equal(nullSub ? "error" : clips ? "ready" : "empty", first.State);
            Assert.Equal(clips ? 1 : 0, first.Videos.Count);
            Assert.True(pictures > 0);
            int firstGifCalls = gifs;
            recovered = true;
            done = new(TaskCreationOptions.RunContinuationsAsynchronously);
            pool.Start(subs);
            var second = await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.EndsWith("photo.jpg", Assert.Single(second.Images).Path);
            if (clips)
            {
                Assert.Equal(firstGifCalls, gifs);
                Assert.Equal(Assert.Single(first.Videos), Assert.Single(second.Videos));
            }
        }
        finally
        {
            GoonOnlineMedia.Materialize = oldMaterialize;
            GoonOnlineMedia.ReleaseTempFile = oldRelease;
        }
    }

    /// <summary>Review findings PV2 and Z4 (row B40): Offline Mode asks Scrolller for no post list.</summary>
    [Fact]
    public async Task OfflineModeSendsNoPostListRequest()
    {
        var settings = ConditioningControlPanel.CoreSettings.Current;
        var wasOffline = settings.OfflineMode;
        int calls = 0;
        ScrolllerSource.SendGraphQlOverride = (_, _) =>
        {
            calls++;
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, "{\"data\":{\"getSubreddit\":{\"id\":\"1\",\"url\":\"/r/test\",\"title\":\"t\",\"isNsfw\":false,\"videoCount\":5,\"children\":{\"iterator\":null,\"items\":[]}}}}"));
        };
        try
        {
            settings.OfflineMode = true;
            Assert.Null(await new ScrolllerSource().FetchPageAsync(new FeedChannelState { Name = "sub1" }, FeedMediaKind.Image, CancellationToken.None));
            Assert.Equal(0, calls);
            Assert.Equal(DateTime.MinValue, ScrolllerSource.OutageUntilUtc);
        }
        finally { settings.OfflineMode = wasOffline; }
    }

    [Fact]
    public async Task QueuedRequestsRespectNullCooldownAndResumeOnValidData()
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        ScrolllerSource.SendGraphQlOverride = (_, _) => ++calls == 2 ? pending.Task :
            Task.FromResult(JsonResponse(HttpStatusCode.OK, calls < 4
                ? "{\"data\":{\"getSubreddit\":null}}"
                : "{\"data\":{\"getSubreddit\":{\"children\":{\"items\":[]}}}}"));
        var src = new ScrolllerSource();
        var a = new FeedChannelState { Name = "one" };
        var b = new FeedChannelState { Name = "two" };
        Task<FeedPage?> Fetch(FeedChannelState ch) => src.FetchPageAsync(ch, FeedMediaKind.Image, CancellationToken.None);
        Assert.Null(await Fetch(a));
        var second = Fetch(b);
        var waiting = Fetch(a);
        pending.SetResult(JsonResponse(HttpStatusCode.OK, "{\"data\":{\"getSubreddit\":null}}"));
        Assert.Null(await second);
        Assert.Null(await waiting);
        Assert.Equal(2, calls);
        Assert.Equal(1, a.NullStrikes);
        Assert.Equal(0, b.NullStrikes);
        Assert.Equal(_now.AddSeconds(30), ScrolllerSource.OutageUntilUtc);
        _now = _now.AddSeconds(31);
        Assert.Null(await Fetch(a));
        Assert.Equal(1, a.NullStrikes);
        Assert.Equal(_now.AddSeconds(60), ScrolllerSource.OutageUntilUtc);
        _now = _now.AddSeconds(61);
        Assert.NotNull(await Fetch(b));
        Assert.Equal(DateTime.MinValue, ScrolllerSource.OutageUntilUtc);
        Assert.Equal(0, ScrolllerSource.ConsecutiveOutageFailures);
    }

    [Fact]
    public async Task MissingPickerNamesDoNotBlockTheFeed()
    {
        int calls = 0;
        ScrolllerSource.SendGraphQlOverride = (_, _) => Task.FromResult(JsonResponse(HttpStatusCode.OK, ++calls <= 4
            ? "{\"data\":{\"getSubreddit\":null}}"
            : "{\"data\":{\"getSubreddit\":{\"children\":{\"items\":[]}}}}"));
        var src = new ScrolllerSource();
        foreach (var name in new[] { "missingA", "missingB" })
        {
            var answer = await src.ProbeSubAsync(name, CancellationToken.None);
            Assert.False(answer.Ok);
            Assert.Null(answer.Error);
        }
        Assert.NotNull(await src.FetchPageAsync(new FeedChannelState { Name = "valid" }, FeedMediaKind.Image, CancellationToken.None));
        Assert.Equal(5, calls);
        Assert.Equal(DateTime.MinValue, ScrolllerSource.OutageUntilUtc);
    }

    [Fact]
    public async Task IsolatedMissingChannelStillRetires()
    {
        ScrolllerSource.SendGraphQlOverride = (_, _) => Task.FromResult(JsonResponse(HttpStatusCode.OK,
            "{\"data\":{\"getSubreddit\":null}}"));
        var src = new ScrolllerSource();
        var missing = new FeedChannelState { Name = "missing" };
        for (int i = 0; i < 3; i++)
            await src.FetchPageAsync(missing, FeedMediaKind.Image, CancellationToken.None);
        Assert.True(missing.Dead);
        Assert.Equal(DateTime.MinValue, ScrolllerSource.OutageUntilUtc);
    }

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
}
