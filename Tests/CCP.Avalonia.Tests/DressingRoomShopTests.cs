using System.Linq;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services.Companion;
using ConditioningControlPanel.Services.PrizeCounter;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The dressing room's shop relay (owner picks 2026-12-10): the room reads the shop state and buys only her
/// rows, and the state it hears is cut down to her tab.</summary>
public class DressingRoomShopTests
{
    [Fact]
    public void TheRoomBuysOnlyHerRows()
    {
        Assert.NotEmpty(Avatar3dCatalog.Shipped.Items);   // the catalogue ships beside the room page
        Assert.True(DressingRoomShop.Allows(PrizeCounterRelay.OpState, null));
        Assert.True(DressingRoomShop.Allows(PrizeCounterRelay.OpBuy, new JObject { ["itemId"] = "av3d.wear.zara-top" }));
        Assert.True(DressingRoomShop.Allows(PrizeCounterRelay.OpBuy, new JObject { ["itemId"] = "av3d.hair.lyra" }));
        Assert.False(DressingRoomShop.Allows(PrizeCounterRelay.OpBuy, new JObject { ["itemId"] = "kart.paint.hearts" }));
        Assert.False(DressingRoomShop.Allows(PrizeCounterRelay.OpBuy, new JObject { ["itemId"] = "av3d.hair.monica" }));   // free, never sold
        Assert.False(DressingRoomShop.Allows(PrizeCounterRelay.OpBuy, null));
        Assert.False(DressingRoomShop.Allows(PrizeCounterRelay.OpEquip, new JObject { ["slot"] = "x" }));
        Assert.False(DressingRoomShop.Allows(PrizeCounterRelay.OpGift, null));
    }

    [Fact]
    public void TheStateIsCutDownToHerTab()
    {
        var state = JObject.Parse("{\"ok\":true,\"sp\":900,\"tier\":2,\"catalogVersion\":\"v2.x\",\"week\":\"2026-W50\",\"ledger\":[1]," +
            "\"prizes\":{\"revision\":3,\"grants\":[\"cos.av3d.hair.lyra\"]}," +
            "\"tabs\":[{\"id\":\"kart\",\"shelves\":[]},{\"id\":\"av3d\",\"shelves\":[{\"rows\":[{\"id\":\"av3d.hair.lyra\",\"priceSp\":360}]}]}]}");
        var cut = DressingRoomShop.Trim(state);
        Assert.Equal(new[] { "ok", "sp", "tier", "catalogVersion", "week", "prizes", "tabs" }, cut.Properties().Select(p => p.Name));
        Assert.Equal(new[] { "av3d" }, cut["tabs"]!.Select(t => (string?)t["id"]));
        var refusal = JObject.Parse("{\"ok\":false,\"reason\":\"insufficient\",\"sp\":10}");
        Assert.Same(refusal, DressingRoomShop.Trim(refusal));
    }
}
