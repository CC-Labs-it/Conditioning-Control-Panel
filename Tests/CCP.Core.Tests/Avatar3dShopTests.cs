using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.Companion;
using ConditioningControlPanel.Services.Companion.Rain;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>The 3D companion's shop (owner picks 2026-12-10): the shipped catalogue holds exactly the sold rows the
/// server sells, the free set stays free, the clamp takes off only what the account does not hold, and her look follows
/// the account through /v2/equip with the Rain sync's rules.</summary>
public class Avatar3dShopTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "CCP.Core", "Services")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    private static Avatar3dCatalog Shipped() =>
        Avatar3dCatalog.Load(Path.Combine(RepoRoot(), "Assets", "web", "dressing", "room", Avatar3dCatalog.FileName));

    [Fact]
    public void TheShippedCatalogueSellsTheFiftyThreeAgreedRows()
    {
        var c = Shipped();
        Assert.Equal(41, c.Items.Count(i => !i.IsHair));
        Assert.Equal(12, c.Items.Count(i => i.IsHair));
        Assert.All(c.Items, i => Assert.Matches("^av3d\\.(wear|hair)\\.[a-z0-9-]+$", i.ShopId));
        Assert.All(c.Items, i => Assert.False(string.IsNullOrWhiteSpace(i.Label)));
        Assert.Equal("av3d.wear.zara-top", c.Part("w:zara_top")!.ShopId);
        Assert.Equal("cos.av3d.hair.lyra", c.Hair("lyra")!.Grant);
        Assert.Equal(new[] { "w:latex_suit", "w:leather_catsuit" }, c.Items.Where(i => i.Prime).Select(i => i.RoomId));
        Assert.Equal("L", c.Part("w:riley_dress")!.Tier);
        Assert.Equal("S", c.Part("w:choker_evie")!.Tier);
        Assert.Equal("av3d.wear.santa-dress", c.Part("w:santa_dress")!.ShopId);   // the 2026-12-15 wardrobe, Santa set first
        Assert.Equal("L", c.Part("w:santa_dress")!.Tier);
        Assert.Equal("S", c.Part("w:santa_hat")!.Tier);
        Assert.Equal("M", c.Part("w:boots_thigh")!.Tier);
        Assert.All(c.Items.Where(i => i.IsHair), i => Assert.Equal("M", i.Tier));
    }

    [Theory]
    [InlineData("outfit_pinup_dress")]
    [InlineData("outfit_warrior_top")]
    [InlineData("underwear_bra")]
    [InlineData("w:underdress")]
    public void TheFreeSetIsNotSold(string part) => Assert.Null(Shipped().Part(part));

    [Theory]
    [InlineData("own")]
    [InlineData("monica")]
    public void TheFreeHairIsNotSold(string hair) => Assert.Null(Shipped().Hair(hair));

    private const string Rec =
        "{\"v\":1,\"look\":\"custom\",\"parts\":[\"outfit_pinup_stockings\",\"w:zara_top\",\"w:choker_evie\",\"w:mystery\"],\"hair\":\"lyra\"," +
        "\"tints\":{\"skin\":\"#8d5a3c\",\"nails\":\"#c0206a\"},\"morphs\":{\"Body_Athletic\":0.4}}";

    [Fact]
    public void TheClampTakesOffOnlyWhatIsSoldAndNotHeld()
    {
        var grants = new HashSet<string>(StringComparer.Ordinal) { "cos.av3d.wear.choker-evie" };
        var rec = Avatar3dShop.Clamp(JObject.Parse(Rec), Shipped(), grants)!;
        Assert.Equal(new[] { "outfit_pinup_stockings", "w:choker_evie", "w:mystery" }, rec["parts"]!.Values<string>());
        Assert.Equal("own", (string?)rec["hair"]);
        Assert.Equal("#8d5a3c", (string?)rec["tints"]!["skin"]);   // colours are never clamped
        Assert.Equal(0.4, (double)rec["morphs"]!["Body_Athletic"]!);
        Assert.Equal(new[] { "w:zara_top", "lyra" }, Avatar3dShop.Blockers(JObject.Parse(Rec), Shipped(), grants));
    }

    [Fact]
    public void UnknownGrantsKeepTheStoredPicks()
    {
        var rec = Avatar3dShop.Clamp(JObject.Parse(Rec), Shipped(), null)!;
        Assert.Equal(4, rec["parts"]!.Count());
        Assert.Equal("lyra", (string?)rec["hair"]);
        Assert.Empty(Avatar3dShop.Blockers(JObject.Parse(Rec), Shipped(), null));
    }

    [Fact]
    public void OwningEverythingClampsNothing()
    {
        var c = Shipped();
        var all = new HashSet<string>(c.Items.Select(i => i.Grant), StringComparer.Ordinal);
        Assert.Equal(Avatar3dLookRecord.ToStored(JObject.Parse(Rec)), Avatar3dShop.ClampStored(Rec, c, all));
    }

    [Fact]
    public void AMissingCatalogueSellsNothing()
    {
        var empty = Avatar3dCatalog.Load(Path.Combine(Path.GetTempPath(), "no-such-folder", "items.json"));
        Assert.Empty(empty.Items);
        Assert.Equal(4, Avatar3dShop.Clamp(JObject.Parse(Rec), empty, new HashSet<string>())!["parts"]!.Count());
        Assert.Empty(Avatar3dCatalog.Parse("{\"rev\":2,\"wear\":[{\"id\":\"a\",\"tier\":\"S\"}]}").Items);
        Assert.Single(Avatar3dCatalog.Parse("{\"rev\":1,\"wear\":[{\"id\":\"a\",\"tier\":\"S\"},{\"id\":\"b\",\"tier\":\"Q\"},{\"tier\":\"S\"}]}").Items);
    }

    // ------------------------------------------------------------------ sync

    private static readonly DateTime T1 = new(2026, 12, 10, 20, 0, 0, DateTimeKind.Utc), T2 = T1.AddMinutes(5);

    [Fact]
    public void TheEquipReplyIsReadAsHerStoredRecord()
    {
        var body = "{\"ok\":true,\"equip\":{\"updatedAt\":\"2026-12-10T20:05:00Z\",\"avatar3d\":" + Rec + "}}";
        var copy = Avatar3dLookSync.ReadEquip(body)!.Value;
        Assert.True(copy.Present);
        Assert.Equal(Avatar3dLookRecord.ToStored(JObject.Parse(Rec)), copy.Look);
        Assert.Equal(T2, copy.UpdatedUtc);
        Assert.False(Avatar3dLookSync.ReadEquip("{\"ok\":true,\"equip\":{\"avatar3d\":null}}")!.Value.Present);
        Assert.Null(Avatar3dLookSync.ReadEquip("{\"ok\":false,\"reason\":\"unavailable\"}"));
        Assert.Null(Avatar3dLookSync.ReadEquip("{\"ok\":true,\"equip\":{\"updatedAt\":\"2026-12-10T20:05:00Z\",\"looks\":{}}}"));   // switch off: no key, no news
    }

    [Fact]
    public void TheSyncDecidesLikeRainsSync()
    {
        var local = Avatar3dLookRecord.ToStored(JObject.Parse(Rec))!;
        var other = local.Replace("lyra", "vera");
        Assert.Equal(RainSyncStep.Push, Avatar3dLookSync.Decide(local, true, T2, new Avatar3dEquipCopy(true, other, T2)));
        Assert.Equal(RainSyncStep.None, Avatar3dLookSync.Decide("", false, null, new Avatar3dEquipCopy(false, "", null)));
        Assert.Equal(RainSyncStep.Push, Avatar3dLookSync.Decide(local, false, null, new Avatar3dEquipCopy(false, "", null)));
        Assert.Equal(RainSyncStep.Adopt, Avatar3dLookSync.Decide(local, false, T1, new Avatar3dEquipCopy(true, other, T2)));
        Assert.Equal(RainSyncStep.Push, Avatar3dLookSync.Decide(local, false, T2, new Avatar3dEquipCopy(true, other, T1)));
        Assert.Equal(RainSyncStep.None, Avatar3dLookSync.Decide(local, false, T1, new Avatar3dEquipCopy(true, local, T2)));
        Assert.Equal(RainSyncStep.Adopt, Avatar3dLookSync.Decide(local, false, null, new Avatar3dEquipCopy(true, other, T1)));
    }

    [Fact]
    public void ThePushCarriesTheRecordOrNullForHerStartLook()
    {
        var body = Avatar3dLookSync.PutBody("u1", Rec);
        Assert.Equal("avatar3d", (string?)body["family"]);
        Assert.Equal("u1", (string?)body["unified_id"]);
        Assert.Equal("lyra", (string?)body["value"]!["hair"]);
        Assert.Equal(JTokenType.Null, Avatar3dLookSync.PutBody("u1", "").Value<JToken>("value")!.Type);
    }

    // avfix-1215 fault 5: CCP-Server's equip family keeps v, look, parts, hair, tints and morphs, never her resting mood.
    // A pushed look with a mood came back "clamped", was adopted, and the open dressing room was put back in her last
    // kept outfit. A copy that differs only by the mood is agreement, and an adopted copy keeps this PC's mood.
    private static string WithMood(string stored, string mood) { var r = JObject.Parse(stored); r["mood"] = mood; return Avatar3dLookRecord.ToStored(r)!; }

    [Fact]
    public void AServerCopyWithoutHerMoodIsTheSameLook()
    {
        var plain = Avatar3dLookRecord.ToStored(JObject.Parse(Rec))!;
        var moody = WithMood(plain, "surprised");
        Assert.Equal(plain, Avatar3dLookSync.ServerShape(moody));
        Assert.Equal(RainSyncStep.None, Avatar3dLookSync.Decide(moody, false, T1, new Avatar3dEquipCopy(true, plain, T2)));
        Assert.Equal(moody, Avatar3dLookSync.KeepMood(plain, moody));
        var other = plain.Replace("lyra", "vera");
        Assert.Equal(WithMood(other, "surprised"), Avatar3dLookSync.KeepMood(other, moody));
        Assert.Equal(other, Avatar3dLookSync.KeepMood(other, plain));
    }

    private sealed class Reply(Func<HttpRequestMessage, string> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer(req)) });
    }

    [Fact]
    public async Task APushedMoodIsAgreedNotAdoptedWhenTheServerDropsIt()
    {
        var plain = Avatar3dLookRecord.ToStored(JObject.Parse(Rec))!;
        var local = WithMood(plain, "flirty");
        var adopted = new List<string>();
        var agreed = new List<string>();
        var http = new HttpClient(new Reply(_ => "{\"ok\":true,\"equip\":{\"updatedAt\":\"2026-12-10T20:05:00Z\",\"avatar3d\":" + plain + "}}"));
        var sync = new Avatar3dLookSync(http, new Avatar3dLookSync.Hooks
        {
            Identity = () => ("u1", "tok"),
            Local = () => (local, true, null),
            Agreed = (look, _) => agreed.Add(look),
            Adopt = (look, _) => adopted.Add(look),
            BaseUrl = "http://127.0.0.1:9",
        });
        await sync.SyncAsync();
        Assert.Empty(adopted);
        Assert.Equal(new[] { local }, agreed);
    }
}
