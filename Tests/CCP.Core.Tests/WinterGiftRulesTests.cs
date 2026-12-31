using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.Season;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests;

public sealed class WinterGiftRulesTests
{
    [Fact]
    public void ReadsStringTypedRepliesLooselyLikeWpf()
    {
        // WPF WinterGiftApi reads with Value<T>, which converts: "true" and "20" still count (shared with WPF, keep it).
        var claim = WinterGiftApi.ParseClaim(JObject.Parse("{\"ok\":\"true\",\"receipt\":{\"sp\":\"60\",\"credited\":\"20\"}}"));
        Assert.True(claim.Ok);
        Assert.Equal(60, claim.Sp);
        Assert.Equal(20, claim.Credited);
        var status = WinterGiftApi.ParseStatus(JObject.Parse("{\"ok\":true,\"open\":\"true\",\"amount\":\"40\"}"));
        Assert.NotNull(status);
        Assert.True(status!.Open);
        Assert.Equal(40, status.Amount);
    }

    [Fact]
    public void ReadsRepliesLikeWpf()
    {
        // WPF WinterGiftApi.ParseStatus: no ok flag still reads the reason.
        Assert.Same(WinterGiftStatus.Off, WinterGiftApi.ParseStatus(JObject.Parse("{\"reason\":\"signin\"}")));
        // WPF WinterGiftApi.ParseClaim: a receipt without sp is still a claim, credit clamps to 0.
        var noSp = WinterGiftApi.ParseClaim(JObject.Parse("{\"ok\":true,\"receipt\":{\"credited\":5}}"));
        Assert.True(noSp.Ok);
        Assert.Null(noSp.Sp);
        Assert.Null(WinterGiftRules.WalletAfterClaim(true, noSp, 40));
        var negative = WinterGiftApi.ParseClaim(JObject.Parse("{\"ok\":true,\"receipt\":{\"sp\":-1,\"credited\":-3}}"));
        Assert.True(negative.Ok);
        Assert.Equal(0, negative.Credited);
        Assert.Null(WinterGiftRules.WalletAfterClaim(true, negative with { Credited = 5 }, 40));
    }

    [Fact]
    public void PollAndWalletRulesMatchReference()
    {
        Assert.Equal(TimeSpan.FromMinutes(20), WinterGiftRules.NextPoll(null));
        var status = new WinterGiftStatus(true, true, false, 5, "2026-12-24", "2026-12-24", 30000);
        Assert.True(status.IsLastDay);
        Assert.Equal(TimeSpan.FromSeconds(50), WinterGiftRules.NextPoll(status));
        Assert.Equal(TimeSpan.FromHours(1), WinterGiftRules.NextPoll(status with { NextInMs = long.MaxValue }));
        var claim = new WinterGiftClaimOutcome(50, 5, null);
        Assert.Equal(50, WinterGiftRules.WalletAfterClaim(true, claim, 40));
        Assert.Null(WinterGiftRules.WalletAfterClaim(false, claim, 40));
        Assert.Null(WinterGiftRules.WalletAfterClaim(true, claim, 60));
    }

    [Fact]
    public async Task WireUsesInjectedClientAndRetriesBusyClaim()
    {
        var handler = new FakeHandler();
        using var http = new HttpClient(handler);
        var api = new WinterGiftApi(http, () => ("account", "token"), "https://example.test");
        var (outcome, account) = await api.ClaimAsync(TestContext.Current.CancellationToken);
        Assert.True(outcome.Ok);
        Assert.Equal(42, outcome.Sp);
        Assert.Equal("account", account);
        Assert.Equal(2, handler.Calls);
        Assert.Equal("/v2/winter/gift/claim", handler.Path);
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        public int Calls;
        public string? Path;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Path = request.RequestUri!.AbsolutePath;
            Assert.Equal("token", Assert.Single(request.Headers.GetValues("X-Auth-Token")));
            var json = Calls == 1 ? "{\"ok\":false,\"reason\":\"busy\"}" :
                "{\"ok\":true,\"receipt\":{\"sp\":42,\"credited\":2}}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }
}
