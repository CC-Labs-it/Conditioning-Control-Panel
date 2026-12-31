using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.Friends;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>The friends wire now in Core, driven by a fake handler only (never the real server).</summary>
public class FriendsApiCoreTests
{
    [Fact]
    public void AvatarOnlyAuthenticatesRelativeFriendsRoute()
    {
        const string proxy = "https://friends.example";
        var id = ("a b", "token-value");
        using var request = FriendAvatar.Request("/v2/friends/avatar/b", proxy, id);
        Assert.Equal("?unified_id=a%20b", request.RequestUri!.Query);
        Assert.Equal("token-value", Assert.Single(request.Headers.GetValues("X-Auth-Token")));
        foreach (var url in new[] { "https://other.example/b", proxy + "/v2/friends/avatar/b", "/other" })
        {
            using var bare = FriendAvatar.Request(url, proxy, id);
            Assert.Empty(bare.RequestUri!.Query);
            Assert.False(bare.Headers.Contains("X-Auth-Token"));
        }
        foreach (var invalid in new[] { "//other.example/b", @"/\other.example/b", "http://other.example/b" })
            Assert.Throws<ArgumentException>(() => FriendAvatar.Request(invalid, proxy, id));
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public int Calls;
        public string? Body, Uri, Token;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Calls++;
            Uri = r.RequestUri!.ToString();
            Body = r.Content == null ? null : await r.Content.ReadAsStringAsync(ct);
            Token = r.Headers.TryGetValues("X-Auth-Token", out var v) ? v.First() : null;
            return answer(r);
        }
    }

    private static HttpResponseMessage Reply(HttpStatusCode s, string body) =>
        new(s) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Theory]
    [InlineData(200, "{\"ok\":true,\"status\":\"sent\"}", SendResult.Sent)]
    [InlineData(200, "{\"ok\":false,\"reason\":\"not_friends\"}", SendResult.NotFriends)]
    [InlineData(429, "", SendResult.TooFast)]
    [InlineData(502, "<html>bad gateway</html>", SendResult.TryLater)]
    public async Task SendIsWordedAndStamped(int status, string body, SendResult expected)
    {
        var h = new Handler(_ => Reply((HttpStatusCode)status, body));
        var api = new FriendsApi(new HttpClient(h), () => ("u_me", "tok"), "http://127.0.0.1:1");
        Assert.Equal(expected, await api.SendAsync("u_1", SendKind.Poke, "hi", null, null, null));
        Assert.Equal("http://127.0.0.1:1/v2/friends/send", h.Uri);
        Assert.Equal("tok", h.Token);
        Assert.Equal("u_me", (string?)JObject.Parse(h.Body!)["unified_id"]);
    }

    [Fact]
    public async Task EveryReplyReachesTheMergedAccountHook()
    {
        (int, string)? seen = null;
        var h = new Handler(_ => Reply(HttpStatusCode.Conflict, "{\"ok\":false,\"reason\":\"merged\"}"));
        var api = new FriendsApi(new HttpClient(h), () => ("u_me", "tok"), "http://127.0.0.1:1",
            (s, b) => { seen = (s, b); return true; });
        await api.ActAsync("remove", "u_1");
        Assert.Equal((409, "{\"ok\":false,\"reason\":\"merged\"}"), seen);
    }

    [Fact]
    public async Task NoAccountSendsNothing()
    {
        var h = new Handler(_ => Reply(HttpStatusCode.OK, "{}"));
        var api = new FriendsApi(new HttpClient(h), () => null, "http://127.0.0.1:1");
        Assert.Null(await api.StateAsync());
        Assert.Equal(0, h.Calls);
    }
}
