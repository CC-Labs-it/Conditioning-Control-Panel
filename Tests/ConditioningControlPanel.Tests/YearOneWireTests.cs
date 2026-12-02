using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Services.PrizeCounter;
using ConditioningControlPanel.Services.Prizes;
using ConditioningControlPanel.Services.Season;
using ConditioningControlPanel.SuperCore;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>The anniversary gift's app wiring (owner 2026-12-02): what the app reads off the gift's answers, when it
/// asks, when the card is owed on this PC, the band as a gift look in the wardrobe, and "Wear them".</summary>
[Collection("LookWardrobe")]
public class YearOneWireTests
{
    private const string Owed = "{\"sparkles\":1000,\"prime_until\":\"2027-01-05T10:30:00.000Z\",\"set\":true,\"set_by\":\"2027-01-14T23:59:59.999Z\",\"card\":\"owed\"}";

    private static JObject Plain(string json) => (JObject)JsonConvert.DeserializeObject(json, new JsonSerializerSettings { DateParseHandling = DateParseHandling.None })!;

    [Fact]
    public void An_owed_gift_is_read_whether_or_not_the_json_reader_made_dates_of_its_times()
    {
        foreach (var o in new[] { JObject.Parse(Owed), Plain(Owed) })
        {
            var p = WinterGiftApi.ParseYearOne(o);
            Assert.NotNull(p);
            Assert.Equal(1000, p!.Sparkles);
            Assert.True(p.Set);
            Assert.Equal(new DateTime(2027, 1, 5, 10, 30, 0, DateTimeKind.Utc), p.PrimeUntil);
            Assert.Equal(DateTimeKind.Utc, p.PrimeUntil!.Value.Kind);
            Assert.Equal(new DateTime(2027, 1, 14, 0, 0, 0), p.SetBy.ToUniversalTime().Date);
        }
    }

    [Fact]
    public void A_seen_card_a_missing_block_and_a_broken_one_are_no_gift()
    {
        Assert.Null(WinterGiftApi.ParseYearOne(null));
        Assert.Null(WinterGiftApi.ParseYearOne(JValue.CreateNull()));
        Assert.Null(WinterGiftApi.ParseYearOne(JObject.Parse(Owed.Replace("\"owed\"", "\"seen\""))));
        Assert.Null(WinterGiftApi.ParseYearOne(JObject.Parse("{\"card\":\"owed\",\"sparkles\":500}")));   // no set_by: not this server's block
        // a Prime account's gift: no pass
        var prime = WinterGiftApi.ParseYearOne(JObject.Parse(Owed.Replace("\"2027-01-05T10:30:00.000Z\"", "null")));
        Assert.NotNull(prime);
        Assert.Null(prime!.PrimeUntil);
    }

    [Fact]
    public void The_claim_and_the_status_carry_the_gift_and_an_ordinary_day_carries_none()
    {
        var claim = WinterGiftApi.ParseClaim(JObject.Parse("{\"ok\":true,\"receipt\":{\"sp\":2400,\"credited\":1500},\"year_one\":" + Owed + "}"));
        Assert.True(claim.Ok);
        Assert.Equal(1500, claim.Credited);
        Assert.NotNull(claim.YearOne);
        Assert.Null(WinterGiftApi.ParseClaim(JObject.Parse("{\"ok\":true,\"receipt\":{\"sp\":900,\"credited\":40}}")).YearOne);

        var status = WinterGiftApi.ParseStatus(JObject.Parse("{\"ok\":true,\"on\":true,\"open\":false,\"claimed\":true,\"amount\":40,\"day\":\"2027-01-08\",\"to\":\"2026-12-31\",\"year_one\":" + Owed + "}"));
        Assert.NotNull(status!.YearOne);
        Assert.Null(WinterGiftApi.ParseStatus(JObject.Parse("{\"ok\":true,\"on\":true,\"open\":true,\"amount\":40}"))!.YearOne);
    }

    [Fact]
    public void The_server_is_asked_in_the_season_and_in_the_gift_window_even_with_the_look_off_and_never_signed_out()
    {
        var before = new DateTime(2026, 12, 21, 23, 59, 0, DateTimeKind.Utc);
        var inside = new DateTime(2027, 1, 20, 12, 0, 0, DateTimeKind.Utc);
        var after = new DateTime(2027, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        Assert.False(YearOneRules.InWindow(before));
        Assert.True(YearOneRules.InWindow(YearOneRules.From));
        Assert.True(YearOneRules.InWindow(inside));
        Assert.False(YearOneRules.InWindow(after));

        Assert.True(WinterGiftService.ShouldAsk(seasonOn: true, signedIn: true, before));
        Assert.True(WinterGiftService.ShouldAsk(seasonOn: false, signedIn: true, inside));
        Assert.False(WinterGiftService.ShouldAsk(seasonOn: false, signedIn: true, before));
        Assert.False(WinterGiftService.ShouldAsk(seasonOn: false, signedIn: true, after));
        Assert.False(WinterGiftService.ShouldAsk(seasonOn: true, signedIn: false, inside));
    }

    [Fact]
    public void A_card_is_owed_once_per_account_and_again_when_the_set_arrives_later()
    {
        var setBy = new DateTime(2027, 1, 14, 23, 59, 59, DateTimeKind.Utc);
        var pass = new YearOnePresent(500, new DateTime(2027, 1, 5, 0, 0, 0, DateTimeKind.Utc), false, setBy);
        var set = new YearOnePresent(0, null, true, setBy);
        var stamps = new Dictionary<string, string>();

        Assert.True(YearOneRules.CardOwed(stamps, "u1", pass));
        Assert.False(YearOneRules.CardOwed(stamps, null, pass));
        Assert.False(YearOneRules.CardOwed(stamps, "u1", null));

        stamps[YearOneRules.StampKey] = YearOneRules.StampValue("u1", pass);
        Assert.False(YearOneRules.CardOwed(stamps, "u1", pass));     // shown here already
        Assert.True(YearOneRules.CardOwed(stamps, "u1", set));       // the free account subscribed: the set's card
        Assert.True(YearOneRules.CardOwed(stamps, "u2", pass));      // somebody else on this PC
    }

    // ---------------------------------------------------------------- the band in the wardrobe

    private sealed class FakeStore : ILookStore
    {
        public readonly HashSet<string> Owned = new(StringComparer.Ordinal);
        public readonly Dictionary<string, string?> Worn = new(StringComparer.Ordinal);
        public readonly List<(string Slot, string? Id)> Equips = new();
        public bool Owns(string itemId) => Owned.Contains(itemId);
        string? ILookStore.Worn(string slot) => Worn.TryGetValue(slot, out var v) ? v : null;
        public bool Equip(string slot, string? itemId) { Equips.Add((slot, itemId)); Worn[slot] = itemId; return true; }
    }

    private static void With(ILookStore store, Action body)
    {
        var was = LookWardrobe.Store;
        LookWardrobe.Store = store;
        try { body(); } finally { LookWardrobe.Store = was; }
    }

    [Fact]
    public void The_band_is_never_on_a_shelf_and_shows_in_the_studio_row_only_to_its_owner()
    {
        Assert.DoesNotContain(ShopPreviewRules.Effects, e => e.Id == DeckLooks.YearOneRow);
        Assert.Null(ShopPreviewRules.Effect(DeckLooks.YearOneRow));              // the preview shop cannot sell it
        Assert.True(ShopPreviewRules.Look(DeckLooks.YearOneRow) is { Gift: true, Slot: "card" });

        var store = new FakeStore();
        With(store, () =>
        {
            Assert.DoesNotContain(LookWardrobe.Choices(WornLooks.Card), c => c.Id == DeckLooks.YearOneRow);
            Assert.False(LookWardrobe.Owned(DeckLooks.YearOneRow));             // price 0 does not make a gift free
            Assert.False(LookWardrobe.Wear(WornLooks.Card, DeckLooks.YearOneRow));
            Assert.Empty(store.Equips);

            store.Owned.Add(DeckLooks.YearOneRow);
            var row = LookWardrobe.Choices(WornLooks.Card);
            var band = row[^1];
            Assert.Equal(DeckLooks.YearOneRow, band.Id);
            Assert.True(band is { Gift: true, Owned: true, Worn: false, Price: 0 });
            Assert.Equal("shop_item_fx_card_year_one_name", band.NameKey);
            Assert.Equal("shop_sheet_tip_fx_card_year_one", band.TipKey);

            Assert.True(LookWardrobe.Wear(WornLooks.Card, DeckLooks.YearOneRow));
            Assert.Equal((WornLooks.Card, (string?)DeckLooks.YearOneRow), store.Equips.Single());   // its own id goes up, never "the default"
            Assert.Equal(DeckLooks.YearOneRow, LookWardrobe.Worn(WornLooks.Card));
            Assert.True(LookWardrobe.Choices(WornLooks.Card)[^1].Worn);
            Assert.Equal(DeckBack.YearOne, DeckLooks.BackOf(LookWardrobe.Worn(WornLooks.Card)));
        });
    }

    [Fact]
    public void The_account_equip_rules_keep_the_band_for_its_owner_and_drop_it_for_anyone_else()
    {
        var wire = new JObject { ["bubble"] = "fx.bubble.soap", ["card"] = DeckLooks.YearOneRow, ["behind"] = "fx.behind.none", ["word"] = "fx.word.classic", ["mix"] = false };
        var read = LookEquipRules.Read(wire);
        Assert.Equal(DeckLooks.YearOneRow, read!.Card);
        Assert.Equal(DeckLooks.YearOneRow, LookEquipRules.Clamp(read, id => id == DeckLooks.YearOneRow).Card);
        Assert.Equal("fx.card.plain", LookEquipRules.Clamp(read, _ => false).Card);

        var (next, why) = LookEquipRules.Apply(LookSet.Default, WornLooks.Card, DeckLooks.YearOneRow, _ => false);
        Assert.Null(next);
        Assert.Equal("not_owned", why);
        (next, why) = LookEquipRules.Apply(LookSet.Default, WornLooks.Card, DeckLooks.YearOneRow, id => id == DeckLooks.YearOneRow);
        Assert.Null(why);
        Assert.Equal(DeckLooks.YearOneRow, next!.Card);
    }

    private static readonly string[] Languages = { "en", "it", "de", "fr", "es", "ja", "ko", "pt-BR", "ru", "zh-CN" };

    private static readonly string[] Keys =
    {
        "shop_item_fx_card_year_one_name", "shop_sheet_tip_fx_card_year_one", "year_one_card_title", "year_one_card_summary",
        "year_one_card_tag", "year_one_card_dates", "year_one_card_line1", "year_one_card_line2", "year_one_card_signed", "year_one_card_wrapped",
        "year_one_card_sparkles", "year_one_card_in_wallet", "year_one_card_pass", "year_one_card_until", "year_one_card_set",
        "year_one_card_never_sold", "year_one_card_set_owned", "year_one_card_set_later", "year_one_card_wear",
    };

    private static JObject Language(string code)
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.Directory.Exists(System.IO.Path.Combine(dir.FullName, "ConditioningControlPanel", "Localization", "Languages"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return Plain(System.IO.File.ReadAllText(System.IO.Path.Combine(dir!.FullName, "ConditioningControlPanel", "Localization", "Languages", code + ".json")));
    }

    [Fact]
    public void The_ten_language_files_name_the_band_and_hold_the_cards_words()
    {
        var en = Language("en");
        foreach (var code in Languages)
        {
            var file = Language(code);
            foreach (var key in Keys)
            {
                var value = (string?)file[key];
                Assert.False(string.IsNullOrWhiteSpace(value), $"{code}: {key}");
                Assert.True(value!.Contains("{0}") == ((string)en[key]!).Contains("{0}"), $"{code}: {key} lost or gained its placeholder");
                Assert.False(value.Contains('!') || value.Contains('\u2014') || value.Contains('\u2013'), $"{code}: {key} breaks the copy rules");
            }
        }
        // the owner's own words, exactly
        Assert.Equal("22 Dec 2025 - 22 Dec 2026", (string?)en["year_one_card_dates"]);
        Assert.Equal("A year of clicks, pops and questionable choices", (string?)en["year_one_card_line1"]);
        Assert.Equal("Thanks for being here :3", (string?)en["year_one_card_line2"]);
        Assert.Equal("the CC Labs team", (string?)en["year_one_card_signed"]);
        Assert.Equal("We wrapped a little gift for you", (string?)en["year_one_card_wrapped"]);
    }

    // ---------------------------------------------------------------- Wear them

    [Fact]
    public void Wear_them_puts_both_on_and_waits_once_for_grants_that_are_still_on_their_way()
    {
        var wasFrame = YearOneWear.WearFrame; var wasBand = YearOneWear.WearBand; var wasAsk = YearOneWear.AskForGrants;
        try
        {
            bool granted = false;
            int frames = 0, bands = 0, asked = 0;
            YearOneWear.WearFrame = id => { Assert.Equal(YearOneRules.Frame, id); frames++; return granted; };
            YearOneWear.WearBand = () => { bands++; return granted; };
            YearOneWear.AskForGrants = () => asked++;

            YearOneWear.Wear();
            Assert.Equal((1, 1, 1), (frames, bands, asked));      // refused: the grants are asked for
            YearOneWear.Wear();
            Assert.Equal((2, 2, 1), (frames, bands, asked));      // a second press does not ask twice

            granted = true;
            PrizeGrants.RaiseGrantsChanged();
            Assert.Equal((3, 3, 1), (frames, bands, asked));      // they landed: worn
            PrizeGrants.RaiseGrantsChanged();
            Assert.Equal((3, 3, 1), (frames, bands, asked));      // and it lets go of the event

            YearOneWear.Wear();
            Assert.Equal((4, 4, 1), (frames, bands, asked));      // owned: straight on, nothing asked
        }
        finally { YearOneWear.WearFrame = wasFrame; YearOneWear.WearBand = wasBand; YearOneWear.AskForGrants = wasAsk; }
    }
}
