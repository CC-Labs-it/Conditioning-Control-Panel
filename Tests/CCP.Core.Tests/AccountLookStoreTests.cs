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
        var stores = new List<AccountLookStore>();
        WornLooks.Changed += changes.Add;
        try
        {
            WornLooks.Wire();
            var account = "account";
            var store = new AccountLookStore(() => account, id => id == "cos.fx.bubble.heart");
            store.Wire();
            stores.Add(store);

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
            foreach (var store in stores) store.Unwire();
            PrizeCounterRelay.LooksProvider = oldProvider;
            BubbleSkinChoice.Worn = oldChoice;
            WornLooks.Source = oldSource;
        }
    }

    [Fact]
    public async Task AnUnownedWornBubbleReadsSoapUntilTheGrantLands()
    {
        var oldSource = WornLooks.Source;
        var oldChoice = BubbleSkinChoice.Worn;
        var oldProvider = PrizeCounterRelay.LooksProvider;
        var owned = false;
        var changes = new List<string>();
        var store = new AccountLookStore(() => "account", id => owned && id == "cos.fx.bubble.heart");
        WornLooks.Changed += changes.Add;
        try
        {
            WornLooks.Wire();
            store.Wire();
            using var http = new HttpClient(new LookReply());
            var relay = new PrizeCounterRelay(http, () => ("account", "token"), () => false, null, null);
            await relay.RelayAsync(PrizeCounterRelay.OpState, new JObject(), null, TestContext.Current.CancellationToken);
            Assert.Equal(BubbleSkinIds.Soap, BubbleSkinChoice.Choose(null, BubbleSkinChoice.Worn?.Invoke()));

            owned = true;
            changes.Clear();
            PrizeGrants.RaiseGrantsChanged();
            Assert.Contains(WornLooks.Bubble, changes);
            Assert.Equal(BubbleSkinIds.Heart, BubbleSkinChoice.Choose(null, BubbleSkinChoice.Worn?.Invoke()));
        }
        finally
        {
            WornLooks.Changed -= changes.Add;
            store.Unwire();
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
