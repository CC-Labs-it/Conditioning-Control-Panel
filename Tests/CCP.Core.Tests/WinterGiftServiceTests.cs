using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.Season;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests;

public sealed class WinterGiftServiceTests
{
    [Fact]
    public void StatusAndClaimRejectMalformedServerData()
    {
        Assert.Null(WinterGiftApi.ParseStatus(JObject.Parse("{\"ok\":true,\"nextInMs\":{}}")));
        Assert.False(WinterGiftApi.ParseClaim(JObject.Parse("{\"ok\":true,\"receipt\":{\"sp\":-1,\"credited\":20}}" )).Ok);
        Assert.False(WinterGiftApi.ParseClaim(JObject.Parse("{\"ok\":true,\"receipt\":{\"sp\":20,\"credited\":\"20\"}}" )).Ok);
    }

    [Fact]
    public void PollAndWalletRulesMatchReference()
    {
        Assert.Equal(TimeSpan.FromMinutes(20), WinterGiftService.NextPoll(null));
        var status = new WinterGiftStatus(true, true, false, 5, "2026-12-24", "2026-12-24", 30000);
        Assert.True(status.IsLastDay);
        Assert.Equal(TimeSpan.FromSeconds(50), WinterGiftService.NextPoll(status));
        Assert.Equal(TimeSpan.FromHours(1), WinterGiftService.NextPoll(status with { NextInMs = long.MaxValue }));
        var claim = new WinterGiftClaimOutcome(50, 5, null);
        Assert.Equal(50, WinterGiftService.WalletAfterClaim(true, claim, 40));
        Assert.Null(WinterGiftService.WalletAfterClaim(false, claim, 40));
        Assert.Null(WinterGiftService.WalletAfterClaim(true, claim, 60));
    }
    [Fact]
    public async Task WireUsesInjectedClientAndRetriesBusyClaim()
    {
        var handler = new FakeHandler();
        using var http = new HttpClient(handler);
        var api = new WinterGiftApi(http, () => ("account", "token"), "https://example.test");
        var (outcome, account) = await api.ClaimAsync();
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
