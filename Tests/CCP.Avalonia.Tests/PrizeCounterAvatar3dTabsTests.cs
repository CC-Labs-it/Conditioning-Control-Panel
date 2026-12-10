using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Avalonia.Views.Games;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The 3D companion on the Prize Counter (owner 2026-12-10, "add the avatar shop to the actual shop we got (a
/// tab)"): the page shows her clothes and hair tabs only when the host sends init.avatar3d, her pieces wear by opening her
/// dressing room, and her rows are not sold while her tabs are hidden.</summary>
public class PrizeCounterAvatar3dTabsTests
{
    [Fact]
    public void Her_tabs_show_only_with_the_switch_her_v2_slot_and_her_room()
    {
        Assert.True(DressingRoomShop.CounterTabsRule(true, "avatar3d_emotes", true));
        Assert.False(DressingRoomShop.CounterTabsRule(false, "avatar3d_emotes", true));   // the 3D switch off
        Assert.False(DressingRoomShop.CounterTabsRule(true, null, true));                 // no V2 slot on this mod
        Assert.False(DressingRoomShop.CounterTabsRule(true, "rain_emotes", true));         // the slot holds Rain
        Assert.False(DressingRoomShop.CounterTabsRule(true, "avatar3d_emotes", false));   // her room is not installed
    }

    [Fact]
    public void Her_rows_are_refused_only_while_her_tabs_are_hidden()
    {
        var buy = new JObject { ["itemId"] = "av3d.wear.latex-suit" };
        Assert.True(DressingRoomShop.CounterRefuses("shop-buy", buy, tabsShow: false));
        Assert.False(DressingRoomShop.CounterRefuses("shop-buy", buy, tabsShow: true));
        Assert.False(DressingRoomShop.CounterRefuses("shop-buy", new JObject { ["itemId"] = "kart.body.petal" }, tabsShow: false));
        Assert.False(DressingRoomShop.CounterRefuses("shop-state", null, tabsShow: false));
    }

    [Fact]
    public void Her_pieces_wear_as_their_own_family()
    {
        Assert.Equal("av3d", GameWindow.CounterWearFamily("av3d.wear.latex-suit"));
        Assert.Equal("av3d", GameWindow.CounterWearFamily("av3d.hair.lyra"));
        Assert.Null(GameWindow.CounterWearFamily("av3d.other.x"));
        Assert.True(PrizeCounterSession.IsHerTab("av3d"));
        Assert.True(PrizeCounterSession.IsHerTab("av3d-hair"));
        Assert.True(PrizeCounterSession.IsHerTab("av3d.hair.lyra"));
        Assert.False(PrizeCounterSession.IsHerTab("kart"));
    }

    [Fact]
    public void Init_carries_her_switch_and_her_wear_family()
    {
        var saved = DressingRoomShop.CounterTabsShow;
        var session = new PrizeCounterSession(_ => { }, () => false, _ => { }, _ => { }, () => null!) { Tab = "av3d-hair" };
        try
        {
            DressingRoomShop.CounterTabsShow = () => true;
            var on = session.Init();
            Assert.True((bool?)on["avatar3d"]);
            Assert.Contains("av3d", on["wears"]!.Values<string>());
            Assert.Equal("av3d-hair", (string?)on["tab"]);

            DressingRoomShop.CounterTabsShow = () => false;
            var off = session.Init();
            Assert.False((bool?)off["avatar3d"]);
            Assert.DoesNotContain("av3d", off["wears"]!.Values<string>());
            Assert.Null((string?)off["tab"]);   // a door that named her tab opens on the first tab instead
        }
        finally { DressingRoomShop.CounterTabsShow = saved; }
    }

    [Fact]
    public void Wear_on_her_piece_opens_her_dressing_room_and_nothing_else()
    {
        var (savedShow, savedOpen) = (DressingRoomShop.CounterTabsShow, PrizeCounterSession.OpenDressingRoom);
        var posts = new List<object>();
        var closes = new List<string>();
        int opens = 0;
        var session = new PrizeCounterSession(posts.Add, () => false, closes.Add, _ => { }, () => null!);
        try
        {
            PrizeCounterSession.OpenDressingRoom = () => opens++;
            DressingRoomShop.CounterTabsShow = () => true;
            session.RouteWearForTest("av3d.wear.latex-suit");
            Assert.Equal(1, opens);
            Assert.Empty(closes);   // the room closes the counter itself when it slides down

            DressingRoomShop.CounterTabsShow = () => false;
            session.RouteWearForTest("av3d.wear.latex-suit");
            Assert.Equal(1, opens);
        }
        finally { (DressingRoomShop.CounterTabsShow, PrizeCounterSession.OpenDressingRoom) = (savedShow, savedOpen); }
    }
}
