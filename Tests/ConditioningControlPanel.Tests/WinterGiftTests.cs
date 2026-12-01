using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Season;
using Newtonsoft.Json.Linq;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>EMI's gift a day (winter lane 5): the wire reading, when the present shows and wiggles, and the wallet rule.</summary>
public class WinterGiftTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        public readonly Queue<(HttpStatusCode Status, string Body)> Replies = new();
        public readonly List<(string Path, string Body, string? Token)> Seen = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            request.Headers.TryGetValues("X-Auth-Token", out var tok);
            Seen.Add((request.RequestUri!.AbsolutePath, request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct),
                tok == null ? null : string.Join(",", tok)));
            var (status, body) = Replies.Count > 0 ? Replies.Dequeue() : (HttpStatusCode.OK, "{\"ok\":false,\"reason\":\"bad\"}");
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static readonly WinterGiftStatus OpenToday = new(true, true, false, 25, "2026-12-15", "2026-12-31", 3_600_000);

    [Fact]
    public void A_status_reply_reads_its_fields()
    {
        var s = WinterGiftApi.ParseStatus(JObject.Parse(
            "{\"ok\":true,\"on\":true,\"day\":\"2026-12-31\",\"to\":\"2026-12-31\",\"open\":true,\"claimed\":false,\"amount\":500,\"nextInMs\":5000}"))!;
        Assert.True(s.On && s.Open && !s.Claimed);
        Assert.Equal(500, s.Amount);
        Assert.True(s.IsLastDay);
        Assert.Equal(5000, s.NextInMs);
        // the 24th is no longer the last day (owner 2026-12-01: the window runs to the 31st)
        var eve = WinterGiftApi.ParseStatus(JObject.Parse(
            "{\"ok\":true,\"on\":true,\"day\":\"2026-12-24\",\"to\":\"2026-12-31\",\"open\":true,\"claimed\":false,\"amount\":100,\"nextInMs\":5000}"))!;
        Assert.Equal(100, eve.Amount);
        Assert.False(eve.IsLastDay);
    }

    [Fact]
    public void Disabled_or_signed_out_reads_as_off_and_no_answer_keeps_what_we_had()
    {
        Assert.Same(WinterGiftStatus.Off, WinterGiftApi.ParseStatus(JObject.Parse("{\"ok\":false,\"reason\":\"disabled\"}")));
        Assert.Same(WinterGiftStatus.Off, WinterGiftApi.ParseStatus(JObject.Parse("{\"ok\":false,\"reason\":\"signin\"}")));
        Assert.Null(WinterGiftApi.ParseStatus(JObject.Parse("{\"ok\":false,\"reason\":\"too_fast\"}")));
        Assert.Null(WinterGiftApi.ParseStatus(null));
    }

    [Fact]
    public void The_present_shows_only_in_season_signed_in_and_on_a_gift_day()
    {
        Assert.True(WinterGiftService.ShouldShow(true, true, OpenToday));
        Assert.True(WinterGiftService.ShouldShow(true, true, OpenToday with { Open = false, Claimed = true }));
        Assert.False(WinterGiftService.ShouldShow(false, true, OpenToday));
        Assert.False(WinterGiftService.ShouldShow(true, false, OpenToday));
        Assert.False(WinterGiftService.ShouldShow(true, true, WinterGiftStatus.Off));
        Assert.False(WinterGiftService.ShouldShow(true, true, null));
        Assert.False(WinterGiftService.ShouldShow(true, true, OpenToday with { Open = false, Claimed = false }));
    }

    [Fact]
    public void It_wiggles_only_unopened_and_never_under_gentle_motion_off_or_a_running_show()
    {
        Assert.True(WinterGiftService.ShouldWiggle(OpenToday, true, false, MotionLevel.Full));
        Assert.False(WinterGiftService.ShouldWiggle(OpenToday with { Open = false, Claimed = true }, true, false, MotionLevel.Full));
        Assert.False(WinterGiftService.ShouldWiggle(OpenToday, true, true, MotionLevel.Full));
        Assert.False(WinterGiftService.ShouldWiggle(OpenToday, true, false, MotionLevel.Off));
        Assert.False(WinterGiftService.ShouldWiggle(OpenToday, false, false, MotionLevel.Full));
    }

    [Fact]
    public void It_asks_again_just_after_the_utc_day_turns_and_never_later_than_an_hour()
    {
        var soon = OpenToday with { NextInMs = 60_000 };
        Assert.Equal(TimeSpan.FromMinutes(1) + WinterGiftService.DayTurnSlack, WinterGiftService.NextPoll(soon));
        Assert.Equal(WinterGiftService.MaxPoll, WinterGiftService.NextPoll(OpenToday with { NextInMs = 10 * 3_600_000 }));
        Assert.Equal(WinterGiftService.RetryPoll, WinterGiftService.NextPoll(null));
    }

    [Fact]
    public void A_gift_receipt_only_ever_raises_the_wallet_of_the_same_account()
    {
        var paid = new WinterGiftClaimOutcome(125, 25, null);
        Assert.Equal(125, WinterGiftService.WalletAfterClaim(true, paid, 100));
        Assert.Null(WinterGiftService.WalletAfterClaim(false, paid, 100));
        Assert.Null(WinterGiftService.WalletAfterClaim(true, paid, 200));          // a local credit the server has not seen stays
        Assert.Null(WinterGiftService.WalletAfterClaim(true, new WinterGiftClaimOutcome(125, 0, null), 100));
        Assert.Null(WinterGiftService.WalletAfterClaim(true, WinterGiftClaimOutcome.Refused("closed"), 100));
    }

    [Fact]
    public async Task A_claim_posts_the_desktop_door_and_retries_a_busy_lock_once()
    {
        var h = new FakeHandler();
        h.Replies.Enqueue((HttpStatusCode.OK, "{\"ok\":false,\"reason\":\"busy\"}"));
        h.Replies.Enqueue((HttpStatusCode.OK, "{\"ok\":true,\"receipt\":{\"claimId\":\"wintergift_2026-12-15\",\"paid\":25,\"credited\":25,\"sp\":125}}"));
        var api = new WinterGiftApi(new HttpClient(h), () => ("u_me00000001", "tok"), "https://example.test");
        var (o, account) = await api.ClaimAsync(TestContext.Current.CancellationToken);
        Assert.True(o.Ok);
        Assert.Equal(125, o.Sp);
        Assert.Equal(25, o.Credited);
        Assert.Equal("u_me00000001", account);
        Assert.Equal(2, h.Seen.Count);
        Assert.All(h.Seen, s => Assert.Equal("/v2/winter/gift/claim", s.Path));
        Assert.Contains("u_me00000001", h.Seen[0].Body);
        Assert.Equal("tok", h.Seen[0].Token);
    }

    [Fact]
    public async Task Signed_out_never_calls_the_server()
    {
        var h = new FakeHandler();
        var api = new WinterGiftApi(new HttpClient(h), () => null, "https://example.test");
        Assert.Same(WinterGiftStatus.Off, await api.StatusAsync(TestContext.Current.CancellationToken));
        Assert.Equal("signin", (await api.ClaimAsync(TestContext.Current.CancellationToken)).Outcome.Reason);
        Assert.Empty(h.Seen);
    }
}
