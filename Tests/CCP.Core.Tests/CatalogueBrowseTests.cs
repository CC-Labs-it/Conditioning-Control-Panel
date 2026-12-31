using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>The list behind Library &gt; Catalogue against a fake website: no network.</summary>
public sealed class CatalogueBrowseTests : IDisposable
{
    private sealed class Fake : HttpMessageHandler
    {
        public readonly List<HttpRequestMessage> Seen = new();
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Answer = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(List()) });

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            lock (Seen) Seen.Add(r);
            return Answer(r, ct);
        }

        public Fake Says(HttpStatusCode status, string body = "")
        {
            Answer = (_, _) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
            return this;
        }
    }

    private const string Home = "https://app.cclabs.app";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ccp-catalogue-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_folder, true); } catch (DirectoryNotFoundException) { } }

    private static string List(string items = "", string rest = "\"matched\":0,\"total\":0,\"top_tags\":[]") =>
        "{\"kind\":\"presets\",\"page\":1,\"page_size\":24," + rest + ",\"items\":[" + items + "]}";

    private static CatalogueListPage Parse(string body, CatalogueKind kind = CatalogueKind.Presets, string home = Home) =>
        new CatalogueBrowse("9.9.9", new Fake(), home).Parse(body, new CatalogueQuery(kind))!;

    private static CatalogueItem Item(CatalogueKind kind = CatalogueKind.Presets, string? address = null) =>
        new(kind, "id-1", "Soft: Start?", "Rowan", address ?? Home + "/api/catalogue/presets/id-1/download");

    [Fact]
    public async Task The_question_carries_no_sign_in_and_only_what_was_asked()
    {
        var web = new Fake();
        var list = new CatalogueBrowse("9.9.9", web);
        Assert.IsType<BrowseResult.Page>(await list.BrowseAsync(new(CatalogueKind.Presets)));
        var asked = web.Seen.Single();
        Assert.Equal(Home + "/api/catalogue/browse?kind=presets&page=1", asked.RequestUri!.AbsoluteUri);
        Assert.Null(asked.Headers.Authorization);
        Assert.False(asked.Headers.Contains("Cookie"));
        Assert.DoesNotContain(asked.Headers, h => h.Key.Contains("Auth", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("9.9.9", asked.Headers.GetValues("X-Client-Version").Single());

        await list.BrowseAsync(new(CatalogueKind.Sessions, " soft & slow ", "très doux", "longest", 3));
        Assert.Equal(Home + "/api/catalogue/browse?kind=sessions&page=3&sort=longest&q=soft%20%26%20slow&tag=tr%C3%A8s%20doux", web.Seen[1].RequestUri!.AbsoluteUri);
    }

    [Fact]
    public void Every_kind_offers_the_orders_the_website_knows_and_no_other_is_sent()
    {
        Assert.Equal(new[] { "views", "newest" }, CatalogueBrowse.Sorts(CatalogueKind.Enhancements));
        Assert.Equal(new[] { "newest", "downloads" }, CatalogueBrowse.Sorts(CatalogueKind.Presets));
        Assert.Equal(new[] { "newest", "downloads", "shortest", "longest" }, CatalogueBrowse.Sorts(CatalogueKind.Sessions));
        Assert.Equal(new[] { "newest", "downloads" }, CatalogueBrowse.Sorts(CatalogueKind.Mods));
        var list = new CatalogueBrowse("9.9.9", new Fake());
        Assert.DoesNotContain("sort", list.ListUrl(new(CatalogueKind.Presets, Sort: "views")));
        Assert.Contains("&sort=views", list.ListUrl(new(CatalogueKind.Enhancements, Sort: "views")));
    }

    [Fact]
    public void A_full_item_is_read_whole()
    {
        var page = Parse(List("""
            {"id":"a","title":"Deep\nRest","description":"Two lines\r\nof text","creator_name":"Rowan","remixer_name":"Ash","tags":["calm","slow",null,3],
             "difficulty":"Hard","duration_minutes":45,"count":12,"approved_at":"2026-12-01T10:00:00Z","thumb_url":"https://pictures.example/a.jpg",
             "download_url":"https://app.cclabs.app/api/catalogue/sessions/a/download","license":"CC BY 4.0","external":false,"brand_new_field":{"x":1}}
            """, "\"matched\":57,\"total\":60,\"top_tags\":[{\"tag\":\"calm\",\"count\":3},{\"count\":1},\"odd\",{\"tag\":\"Calm\"}]"), CatalogueKind.Sessions);
        Assert.Equal((57, 60, 24, true), (page.Matched, page.Total, page.PageSize, page.HasMore));
        Assert.Equal(new[] { "calm" }, page.TopTags);
        var item = page.Items.Single();
        Assert.Equal(("a", "Deep Rest", "Rowan", "Ash", "hard", 45, 12), (item.Id, item.Title, item.Creator, item.Remixer, item.Difficulty, item.Minutes, item.Count));
        Assert.Equal(new[] { "calm", "slow", "3" }, item.Tags);
        Assert.Equal("https://pictures.example/a.jpg", item.ThumbUrl);
        Assert.False(item.External);
        Assert.Equal(("CC BY 4.0", "CC BY 4.0"), (item.License, item.ToEntry().License));
        Assert.Null(Parse(List("""{"id":"b","download_url":"https://app.cclabs.app/b","license":null}""")).Items.Single().License);
    }

    [Fact]
    public void Missing_and_odd_fields_never_cost_the_other_items()
    {
        const string ok = "\"download_url\":\"https://app.cclabs.app/x\"";
        var page = Parse(List($"null, 7, {{}}, {{\"id\":\"no-address\"}}, {{\"id\":\"bare\",{ok}}}, {{\"id\":\"bare\",\"title\":\"twice\",{ok}}}, "
            + $"{{\"id\":\"odd\",\"title\":{{}},\"tags\":\"no\",\"count\":\"8\",\"duration_minutes\":-4,\"thumb_url\":5,\"vr\":\"x\",{ok}}}", "\"matched\":\"x\""));
        Assert.Equal(new[] { "bare", "odd" }, page.Items.Select(i => i.Id));
        Assert.Equal(("bare", "", 0), (page.Items[0].Title, page.Items[0].Creator, page.Items[0].Count));
        Assert.Equal((8, (int?)null, (string?)null), (page.Items[1].Count, page.Items[1].Minutes, page.Items[1].ThumbUrl));
        Assert.False(page.HasMore);
        Assert.Empty(page.TopTags);
        Assert.Equal(200, Parse(List($"{{\"id\":\"long\",\"title\":\"{new string('x', 5000)}\",{ok}}}")).Items.Single().Title.Length);
    }

    [Theory]
    [InlineData("https://app.cclabs.app/api/catalogue/presets/a/download", true)]
    [InlineData("https://APP.cclabs.app:443/a", true)]
    [InlineData("http://app.cclabs.app/a", false)]
    [InlineData("https://app.cclabs.app:8443/a", false)]
    [InlineData("https://app.cclabs.app.evil.example/a", false)]
    [InlineData("https://evil.example/app.cclabs.app", false)]
    [InlineData("https://app.cclabs.app@evil.example/a", false)]
    [InlineData("https://name:word@app.cclabs.app/a", false)]
    [InlineData("//evil.example/a", false)]
    [InlineData("/api/a", false)]
    [InlineData("file:///C:/a.json", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public async Task Only_the_catalogue_s_own_host_is_listed_or_downloaded(string? address, bool allowed)
    {
        var json = address == null ? "null" : $"\"{address}\"";
        Assert.Equal(allowed ? 1 : 0, Parse(List($"{{\"id\":\"a\",\"download_url\":{json}}}")).Items.Count);
        var web = new Fake().Says(HttpStatusCode.OK, "{}");
        var got = await new CatalogueBrowse("9.9.9", web).DownloadAsync(Item(address: address ?? ""), _folder);
        Assert.Equal(allowed ? CatalogueFetch.Saved : CatalogueFetch.Refused, got.Outcome);
        Assert.Equal(allowed ? 1 : 0, web.Seen.Count);
    }

    [Theory]
    [InlineData("http://127.0.0.1:8799", "http://localhost:8799/a", true)]
    [InlineData("http://localhost:8799", "http://127.0.0.1:8799/a", true)]
    [InlineData("http://127.0.0.1:8799", "http://localhost:9000/a", false)]
    [InlineData("http://127.0.0.1:8799", "https://localhost:8799/a", false)]
    [InlineData("http://127.0.0.1:8799", "https://app.cclabs.app/a", false)]
    [InlineData(Home, "https://localhost/a", false)]
    [InlineData(Home, "https://127.0.0.1/a", false)]
    public void Loopback_names_are_one_host_only_under_a_loopback_base(string home, string address, bool same) =>
        Assert.Equal(same, new CatalogueBrowse("9.9.9", new Fake(), home).SameHost(address));

    [Fact]
    public void A_page_past_the_end_has_no_more() =>
        Assert.False(Parse(List(rest: "\"matched\":57,\"total\":57,\"top_tags\":[]")).HasMore);

    [Theory]
    [InlineData("https://pictures.example/a.jpg", Home, true)]
    [InlineData("http://pictures.example/a.jpg", Home, false)]
    [InlineData("data:image/png;base64,AAAA", Home, false)]
    [InlineData("http://127.0.0.1:8799/thumbs/a.jpg", "http://127.0.0.1:8799", true)]
    [InlineData("http://127.0.0.1:9000/thumbs/a.jpg", "http://127.0.0.1:8799", false)]
    [InlineData("https://pictures.example/a.jpg", "http://127.0.0.1:8799", false)]
    public void Pictures_are_https_and_a_stand_in_shows_only_its_own(string url, string home, bool allowed) =>
        Assert.Equal(allowed, new CatalogueBrowse("9.9.9", new Fake(), home).PictureAllowed(url));

    [Theory]
    [InlineData(200, "<html>sign in to this wifi", typeof(BrowseResult.ServerFault))]
    [InlineData(200, "[]", typeof(BrowseResult.ServerFault))]
    [InlineData(200, "{\"items\":{}}", typeof(BrowseResult.ServerFault))]
    [InlineData(302, "", typeof(BrowseResult.ServerFault))]
    [InlineData(400, "{\"error\":\"invalid_kind\"}", typeof(BrowseResult.ServerFault))]
    [InlineData(404, "<html>", typeof(BrowseResult.NotThereYet))]
    [InlineData(429, "{\"error\":\"rate_limited\"}", typeof(BrowseResult.Busy))]
    [InlineData(500, "{\"error\":\"server_error\"}", typeof(BrowseResult.ServerFault))]
    public async Task Each_answer_has_its_own_state(int status, string body, Type expected) =>
        Assert.IsType(expected, await new CatalogueBrowse("9.9.9", new Fake().Says((HttpStatusCode)status, body)).BrowseAsync(new(CatalogueKind.Presets)));

    [Fact]
    public async Task No_connection_is_offline_and_a_test_profile_never_asks()
    {
        var web = new Fake { Answer = (_, _) => throw new HttpRequestException("no route") };
        Assert.IsType<BrowseResult.Offline>(await new CatalogueBrowse("9.9.9", web).BrowseAsync(new(CatalogueKind.Mods)));

        web = new Fake();
        var closed = new CatalogueBrowse("9.9.9", web, CatalogueClient.ResolveBaseUrl(null, sandboxed: true));
        Assert.IsType<BrowseResult.TestProfile>(await closed.BrowseAsync(new(CatalogueKind.Mods)));
        Assert.Equal(CatalogueFetch.Refused, (await closed.DownloadAsync(Item(), _folder)).Outcome);
        Assert.Null(await closed.PictureAsync("https://pictures.example/a.jpg"));
        Assert.Empty(web.Seen);
    }

    [Fact]
    public async Task A_newer_search_cancels_the_one_before_it()
    {
        var stopped = new TaskCompletionSource();
        var web = new Fake();
        web.Answer = async (r, ct) =>
        {
            if (r.RequestUri!.Query.Contains("q=old"))
                try { await Task.Delay(Timeout.Infinite, ct); }
                catch (OperationCanceledException) { stopped.SetResult(); throw; }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(List()) };
        };
        var list = new CatalogueBrowse("9.9.9", web);
        var old = list.LatestAsync(new(CatalogueKind.Presets, "old"));
        Assert.IsType<BrowseResult.Page>(await list.LatestAsync(new(CatalogueKind.Presets, "new")));
        Assert.Null(await old);
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));

        using var away = new CancellationTokenSource();
        var left = list.LatestAsync(new(CatalogueKind.Presets, "old again"), away.Token);
        stopped = new TaskCompletionSource();
        away.Cancel();
        Assert.Null(await left);
    }

    private sealed class Endless : Stream
    {
        public long Given;
        public override int Read(byte[] buffer, int offset, int count) { Array.Fill(buffer, (byte)' ', offset, count); Given += count; return count; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task An_endless_answer_stops_at_the_cap()
    {
        var pours = new List<Endless>();
        var web = new Fake
        {
            Answer = (_, _) =>
            {
                pours.Add(new Endless());
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(pours[^1]) });
            },
        };
        var list = new CatalogueBrowse("9.9.9", web);
        Assert.IsType<BrowseResult.ServerFault>(await list.BrowseAsync(new(CatalogueKind.Presets)));
        Assert.Equal((CatalogueFetch.Failed, null), await list.DownloadAsync(Item(), _folder));
        Assert.Null(await list.PictureAsync("https://pictures.example/a.jpg"));
        Assert.True(pours[0].Given <= CatalogueBrowse.ListMaxBytes + 64 * 1024 && pours[1].Given <= CatalogueBrowse.FileMaxBytes + 64 * 1024
            && pours[2].Given <= CatalogueBrowse.PictureMaxBytes + 64 * 1024, string.Join(" ", pours.Select(p => p.Given)));
        Assert.False(Directory.Exists(_folder));
    }

    [Theory]
    [InlineData(CatalogueKind.Presets, "Soft: Start?", "Soft Start.preset.json")]
    [InlineData(CatalogueKind.Sessions, "..\\..\\up", "up.session.json")]
    [InlineData(CatalogueKind.Sessions, "NUL", "catalogue.session.json")]
    [InlineData(CatalogueKind.Presets, "???", "catalogue.preset.json")]
    public async Task A_download_lands_in_the_given_folder_under_a_dropped_file_s_name(CatalogueKind kind, string title, string expected)
    {
        var got = await new CatalogueBrowse("9.9.9", new Fake().Says(HttpStatusCode.OK, "{\"a\":1}")).DownloadAsync(Item(kind) with { Title = title }, _folder);
        Assert.Equal((CatalogueFetch.Saved, Path.Combine(_folder, expected)), got);
        Assert.Equal("{\"a\":1}", File.ReadAllText(got.Path!));
    }

    [Fact]
    public async Task Only_presets_and_sessions_are_downloaded_here()
    {
        var web = new Fake();
        var list = new CatalogueBrowse("9.9.9", web);
        foreach (var item in new[] { Item(CatalogueKind.Mods), Item(CatalogueKind.Enhancements), Item() with { External = true } })
            Assert.Equal(CatalogueFetch.Refused, (await list.DownloadAsync(item, _folder)).Outcome);
        Assert.Empty(web.Seen);
        foreach (var (status, outcome) in new[] { (HttpStatusCode.NotFound, CatalogueFetch.Gone), (HttpStatusCode.Gone, CatalogueFetch.Gone), (HttpStatusCode.InternalServerError, CatalogueFetch.Failed), (HttpStatusCode.TooManyRequests, CatalogueFetch.Failed) })
            Assert.Equal(outcome, (await new CatalogueBrowse("9.9.9", new Fake().Says(status)).DownloadAsync(Item(), _folder)).Outcome);
        web.Answer = (_, _) => throw new HttpRequestException();
        Assert.Equal(CatalogueFetch.Offline, (await list.DownloadAsync(Item(), _folder)).Outcome);
    }

    [Fact]
    public void Mods_are_always_the_creator_s_and_the_website_page_follows_the_kind()
    {
        Assert.True(Parse(List("{\"id\":\"m\",\"external\":false,\"download_url\":\"https://app.cclabs.app/m\"}"), CatalogueKind.Mods).Items.Single().External);
        var list = new CatalogueBrowse("9.9.9", new Fake());
        Assert.Equal(new[] { "/catalogue", "/catalogue/presets", "/catalogue/sessions", "/catalogue/mods" },
            Enum.GetValues<CatalogueKind>().Select(k => list.WebsiteUrl(k)[Home.Length..]));
    }

    [Fact]
    public void An_added_item_is_remembered_by_kind_and_forgotten_when_it_is_gone()
    {
        var file = Path.Combine(_folder, CatalogueAdded.FileName);
        var added = new CatalogueAdded(file);
        Assert.Null(added.Find(CatalogueKind.Presets, "a", _ => true));
        added.Remember(CatalogueKind.Presets, "a", "local-1");
        Assert.Equal("local-1", new CatalogueAdded(file).Find(CatalogueKind.Presets, "a", _ => true));
        Assert.Null(added.Find(CatalogueKind.Sessions, "a", _ => true));
        Assert.Null(added.Find(CatalogueKind.Presets, "a", place => place != "local-1"));
        Assert.Null(new CatalogueAdded(file).Find(CatalogueKind.Presets, "a", _ => true));

        File.WriteAllText(file, "{ not a list");
        added = new CatalogueAdded(file);
        Assert.Null(added.Find(CatalogueKind.Presets, "a", _ => true));
        added.Remember(CatalogueKind.Mods, "b", "x");
        Assert.Equal("x", new CatalogueAdded(file).Find(CatalogueKind.Mods, "b", _ => true));
    }
}
