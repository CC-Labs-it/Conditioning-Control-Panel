using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Services.Fyp.Online;
using ConditioningControlPanel.Services.GoonGame;
using ConditioningControlPanel.Services.Tc;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// T&amp;C "Waiting for Scrolller media" with everything switched on (member report, 17 to 25 December 2026): a yes on the
/// game's own picture card starts its feed, and the device cache then refused every file because the Library's source was
/// still "local", the default. Also: an empty feed says why.
/// </summary>
[Collection(nameof(ScrolllerOutageBackoffTests))]   // the Scrolller seams are process-wide; this collection runs alone
public sealed class ScrolllerOwnChoiceTests : IDisposable
{
    private const string Url = "https://images.scrolller.com/some/photo-12345.jpg";
    private static readonly byte[] Jpeg = { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 };
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ccp-own-choice-" + Guid.NewGuid().ToString("N"));
    private readonly List<(ScrolllerMiss Why, string Detail)> _misses = new();
    private readonly (Func<string?> Root, Func<bool> Library, Func<bool> Own, bool Inline, bool Check) _old =
        (ScrolllerDiskCache.RootProvider, ScrolllerDiskCache.RemoteConsent, ScrolllerDiskCache.OwnChoiceConsent,
            ScrolllerDiskCache.WarmInline, ScrolllerDiskCache.FormatCheck);

    public ScrolllerOwnChoiceTests()
    {
        ScrolllerDiskCache.ResetForTests();
        ScrolllerDiskCache.RootProvider = () => _dir;
        ScrolllerDiskCache.FormatCheck = true;
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        ScrolllerDiskCache.ResetForTests();
        (ScrolllerDiskCache.RootProvider, ScrolllerDiskCache.RemoteConsent, ScrolllerDiskCache.OwnChoiceConsent,
            ScrolllerDiskCache.WarmInline, ScrolllerDiskCache.FormatCheck) = _old;
        try { Directory.Delete(_dir, true); } catch { }
    }

    private void Miss(ScrolllerMiss why, string detail) { lock (_misses) _misses.Add((why, detail)); }

    private sealed class Answer(Func<HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(reply());
    }

    private Task<string?> Download(Func<HttpResponseMessage> reply) => ScrolllerDiskCache.DownloadAsync(Url, null,
        DtrhRemoteMedia.MaxCopyBytes, CancellationToken.None, new HttpClient(new Answer(reply)), Miss);

    private static HttpResponseMessage Ok(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

    [Fact]
    public async Task A_games_own_yes_gets_the_file_while_the_library_stays_local()
    {
        Assert.NotNull(await Download(() => Ok(Jpeg)));
        ScrolllerDiskCache.RemoteConsent = () => false;   // consent given, the Library's source is "local"
        Assert.Null(await ScrolllerDiskCache.GetOrFetchAsync(Url, null, CancellationToken.None));   // the Library's own surfaces: unchanged
        bool chosen = true;
        Task<string?> Own() => ScrolllerDiskCache.GetOrFetchForOwnChoiceAsync(Url, null, DtrhRemoteMedia.MaxCopyBytes, () => chosen, Miss, CancellationToken.None);
        Assert.NotNull(await Own());
        chosen = false;   // the choice is taken back while the pool still runs
        Assert.Null(await Own());
        chosen = true;
        ScrolllerDiskCache.OwnChoiceConsent = () => false;   // no yes to remote media at all
        Assert.Null(await Own());
        Assert.Empty(_misses);
    }

    [Fact]
    public async Task Offline_Mode_fetches_no_file_and_gives_no_reason_but_plays_what_is_here()
    {
        Assert.NotNull(await Download(() => Ok(Jpeg)));
        var s = ConditioningControlPanel.CoreSettings.Current;
        bool was = s.OfflineMode;
        try
        {
            s.OfflineMode = true;
            Task<string?> Own(string url) => ScrolllerDiskCache.GetOrFetchForOwnChoiceAsync(url, null, 1 << 20, () => true, Miss, CancellationToken.None);
            Assert.NotNull(await Own(Url));
            Assert.Null(await Own(Url.Replace("12345", "99999")));
            Assert.Empty(_misses);   // a try would have said "unreachable" or left a file
        }
        finally { s.OfflineMode = was; }
    }

    [Fact]
    public async Task A_refused_or_replaced_answer_is_unreachable()
    {
        Assert.Null(await Download(() => new HttpResponseMessage(HttpStatusCode.Forbidden)));
        Assert.Null(await Download(() => Ok(Encoding.UTF8.GetBytes("<!doctype html><html><body>blocked</body></html>"))));
        Assert.Null(await Download(() => throw new HttpRequestException("no route")));
        Assert.Equal(3, _misses.Count);
        Assert.All(_misses, m => Assert.Equal(ScrolllerMiss.Unreachable, m.Why));
        Assert.Equal("HTTP 403", _misses[0].Detail);
    }

    [Fact]
    public async Task A_folder_that_cannot_be_written_is_not_saved_and_the_detail_names_no_path()
    {
        Assert.NotNull(await Download(() => Ok(Jpeg)));   // the book is loaded
        Directory.Delete(_dir, true);
        Assert.Null(await Download(() => Ok(Jpeg)));
        var miss = Assert.Single(_misses);
        Assert.Equal(ScrolllerMiss.NotSaved, miss.Why);
        Assert.DoesNotContain(Path.GetFileName(_dir), miss.Detail);
        Assert.DoesNotContain("\\", miss.Detail);
    }

    [Fact]
    public void Clips_without_a_picture_still_say_why()
    {
        var clips = new[] { "c" };
        Assert.Equal("unreachable", (string?)TcMediaRules.Feed(Array.Empty<string>(), clips, 0, ScrolllerMiss.Unreachable)["reason"]);
        Assert.Null(TcMediaRules.Feed(new[] { "a" }, clips, 0, ScrolllerMiss.Unreachable)["reason"]);
    }

    [Theory]
    [InlineData("files", "unreachable")]
    [InlineData("save", "not-saved")]
    [InlineData("list", "unreachable")]
    [InlineData("nothing", "empty")]
    [InlineData("spent", "used-up")]
    [InlineData("off", null)]
    public async Task An_empty_pool_says_why(string fault, string? expected)
    {
        var oldSend = ScrolllerSource.SendGraphQlOverride;
        bool oldGap = ScrolllerSource.SkipMinRequestGapForTests;
        ScrolllerSource.SkipMinRequestGapForTests = true;
        ScrolllerSource.ResetOutageStateForTests();
        ScrolllerSource.SendGraphQlOverride = (_, _) =>
        {
            var items = fault == "nothing" ? new JArray() : new JArray(new JObject
            {
                ["id"] = 1,
                ["mediaSources"] = new JArray(new JObject { ["url"] = Url, ["width"] = 480, ["height"] = 480 }),
            });
            return Task.FromResult(new HttpResponseMessage(fault == "list" ? HttpStatusCode.BadRequest : HttpStatusCode.OK)
            {
                Content = new StringContent(new JObject { ["data"] = new JObject { ["getSubreddit"] = new JObject
                    { ["children"] = new JObject { ["items"] = items } } } }.ToString(), Encoding.UTF8, "application/json"),
            });
        };
        var done = new TaskCompletionSource<GoonOnlineMedia.Snapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            if (fault == "spent") ScrolllerAllowance.ApplyLimits(0, 0, 0, 0);
            if (fault == "off") ScrolllerPolicy.Apply(false, null);   // the server's switch: nothing the player can act on
            using var pool = GoonOnlineMedia.ForGame("tc", s =>
            {
                if (s.State == "loading") Assert.Equal(ScrolllerMiss.None, s.Miss); else done.TrySetResult(s);
            });
            pool.OwnChoiceDownload = (_, miss, _) =>
            {
                if (fault == "save") { miss(ScrolllerMiss.NotSaved, "disk"); miss(ScrolllerMiss.Unreachable, "later"); }
                else miss(ScrolllerMiss.Unreachable, "HTTP 403");
                return Task.FromResult<string?>(null);
            };
            pool.Start(new[] { "tcwhy" + fault });
            var snap = await done.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Empty(snap.Images);
            var feed = TcMediaRules.Feed(Array.Empty<string>(), Array.Empty<string>(), 0, snap.Miss);
            Assert.Equal(expected, (string?)feed["reason"]);
            Assert.Null(TcMediaRules.Feed(new[] { "a" }, Array.Empty<string>(), 0, snap.Miss)["reason"]);   // pictures arrived: no reason
        }
        finally
        {
            ScrolllerPolicy.Apply(true, null);
            ScrolllerAllowance.ApplyLimits(null, null, null, null);
            ScrolllerSource.SendGraphQlOverride = oldSend;
            ScrolllerSource.SkipMinRequestGapForTests = oldGap;
            ScrolllerSource.ResetOutageStateForTests();
        }
    }
}
