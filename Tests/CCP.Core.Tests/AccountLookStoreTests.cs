using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.BubbleCore;
using ConditioningControlPanel.Services.PrizeCounter;
using ConditioningControlPanel.Services.Prizes;
using ConditioningControlPanel.Services.Prizes.AccountLooks;
using Newtonsoft.Json.Linq;
using Xunit;

namespace ConditioningControlPanel.Tests;

public class AccountLookStoreTests
{
    [Theory]
    [InlineData(PrizeCounterRelay.OpState)]
    [InlineData(PrizeCounterRelay.OpEquip)]
    public async Task CounterReplyChangesTheWornBubbleAndNotifiesItsSlot(string op)
    {
        var oldSource = WornLooks.Source;
        var oldChoice = BubbleSkinChoice.Worn;
        var oldProvider = PrizeCounterRelay.LooksProvider;
        var changes = new List<string>();
        WornLooks.Changed += changes.Add;
        try
        {
            WornLooks.Wire();
            var account = "account";
            new AccountLookStore(() => account).Wire();

            using var http = new HttpClient(new LookReply());
            var relay = new PrizeCounterRelay(http, () => ("account", "token"), () => false, null, null);
            var request = new JObject { ["slot"] = WornLooks.Bubble, ["itemId"] = "fx.bubble.spiral" };
            await relay.RelayAsync(op, request, null, TestContext.Current.CancellationToken);
            await relay.RelayAsync(op, request, null, TestContext.Current.CancellationToken);

            Assert.Equal(BubbleSkinIds.Heart, BubbleSkinChoice.Choose(null, BubbleSkinChoice.Worn?.Invoke()));
            Assert.Equal(new[] { WornLooks.Bubble }, changes);

            account = "other-account";
            Assert.Equal(BubbleSkinIds.Soap, BubbleSkinChoice.Choose(null, BubbleSkinChoice.Worn?.Invoke()));
        }
        finally
        {
            WornLooks.Changed -= changes.Add;
            PrizeCounterRelay.LooksProvider = oldProvider;
            BubbleSkinChoice.Worn = oldChoice;
            WornLooks.Source = oldSource;
        }
    }

    private sealed class LookReply : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok":true,"equip":{"bubble":"fx.bubble.heart"}}"""),
            });
    }
}
