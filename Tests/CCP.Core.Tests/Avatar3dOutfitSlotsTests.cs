using ConditioningControlPanel.Services.Companion;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>Her saved outfits (round 3, Mort): numbered slots of look records, at most six, checked like the look
/// record itself, kept in their shortest stored form.</summary>
public class Avatar3dOutfitSlotsTests
{
    private const string Pinup = "{\"v\":1,\"look\":\"pinup\",\"parts\":[\"outfit_pinup_dress\"],\"hair\":\"own\",\"tints\":{},\"morphs\":{}}";

    [Fact]
    public void ThePagesListIsCheckedSlotBySlotAndKeptShort()
    {
        var raw = JArray.Parse($"[null,{Pinup},{{\"v\":7}},null]");
        var list = Avatar3dOutfitSlots.Normalize(raw);
        Assert.Equal(2, list.Count);                         // a bad record is an empty slot, trailing gaps are dropped
        Assert.Null(list[0]);
        Assert.Equal("pinup", (string?)list[1]!["look"]);
        var stored = Avatar3dOutfitSlots.ToStored(list);
        Assert.StartsWith("[null,{", stored);
        Assert.Equal("pinup", (string?)Avatar3dOutfitSlots.Slot(stored, 2)!["look"]);
        Assert.Null(Avatar3dOutfitSlots.Slot(stored, 1));
        Assert.Null(Avatar3dOutfitSlots.Slot(stored, 3));
        Assert.Null(Avatar3dOutfitSlots.Slot(stored, 0));
    }

    [Fact]
    public void NeverMoreThanSixAndNothingFromJunk()
    {
        var eight = new JArray();
        for (int i = 0; i < 8; i++) eight.Add(JObject.Parse(Pinup));
        Assert.Equal(Avatar3dOutfitSlots.Max, Avatar3dOutfitSlots.Normalize(eight).Count);
        Assert.Empty(Avatar3dOutfitSlots.Read("not json"));
        Assert.Empty(Avatar3dOutfitSlots.Read("{\"v\":1}"));
        Assert.Empty(Avatar3dOutfitSlots.Read(""));
        Assert.Equal("", Avatar3dOutfitSlots.ToStored(Avatar3dOutfitSlots.Normalize(JArray.Parse("[null,null]"))));
    }
}
