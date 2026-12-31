using System.Linq;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Companion;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>The 3D companion's look record (owner 2026-12-10: what she wears is saved): the one stored shape, what a
/// bad member does, and that it survives a settings round trip.</summary>
public class Avatar3dLookRecordTests
{
    private const string Full =
        "{\"v\":1,\"look\":\"custom\",\"parts\":[\"outfit_pinup_heels\",\"w:choker_evie\"],\"hair\":\"monica\"," +
        "\"tints\":{\"hair\":\"#2B1A12\",\"eyes\":\"#4a7bd0\"},\"morphs\":{\"Body_Athletic\":0.4,\"Body_HipsBigger\":0}}";

    [Fact]
    public void ARecordKeepsItsShapeAndStoresOneForm()
    {
        var rec = Avatar3dLookRecord.Read(Full)!;
        Assert.Equal(new[] { "v", "look", "parts", "hair", "tints", "morphs" }, rec.Properties().Select(p => p.Name));
        Assert.Equal(1, (int)rec["v"]!);
        Assert.Equal("custom", (string?)rec["look"]);
        Assert.Equal(new[] { "outfit_pinup_heels", "w:choker_evie" }, rec["parts"]!.Values<string>());
        Assert.Equal("monica", (string?)rec["hair"]);
        Assert.Equal("#2b1a12", (string?)rec["tints"]!["hair"]);      // colours lower case
        Assert.Equal(0.4, (double)rec["morphs"]!["Body_Athletic"]!);
        Assert.Null(rec["morphs"]!["Body_HipsBigger"]);                 // a zero shape is not kept
        // stored form is stable: writing what was read gives the same text
        var stored = Avatar3dLookRecord.ToStored(rec)!;
        Assert.Equal(stored, Avatar3dLookRecord.ToStored(Avatar3dLookRecord.Read(stored)));
    }

    [Fact]
    public void BadMembersAreDroppedOneByOneNeverTheWholeRecord()
    {
        var rec = Avatar3dLookRecord.Normalize(JObject.Parse(
            "{\"v\":1,\"look\":\"<b>\",\"parts\":[\"ok_part\",\"ok_part\",\"../x\",5,null],\"hair\":\"a b\"," +
            "\"tints\":{\"hair\":\"red\",\"eyes\":\"#00ff00\",\"x y\":\"#000000\"},\"morphs\":{\"big\":7,\"neg\":-1,\"txt\":\"1\"}}"))!;
        Assert.Equal("custom", (string?)rec["look"]);
        Assert.Equal(new[] { "ok_part" }, rec["parts"]!.Values<string>());
        Assert.Equal("own", (string?)rec["hair"]);
        Assert.Equal(new[] { "eyes" }, ((JObject)rec["tints"]!).Properties().Select(p => p.Name));
        Assert.Equal(1.0, (double)rec["morphs"]!["big"]!);              // clamped to 0..1
        Assert.Null(rec["morphs"]!["neg"]);
        Assert.Null(rec["morphs"]!["txt"]);
    }

    [Fact]
    public void OnlyAVersionOneObjectIsARecord()
    {
        Assert.Null(Avatar3dLookRecord.Read(""));
        Assert.Null(Avatar3dLookRecord.Read("not json"));
        Assert.Null(Avatar3dLookRecord.Read("[1]"));
        Assert.Null(Avatar3dLookRecord.Read("{\"v\":2,\"parts\":[]}"));
        Assert.Null(Avatar3dLookRecord.Read("{\"parts\":[]}"));
        Assert.Null(Avatar3dLookRecord.Normalize(null));
        // an empty version 1 record is valid: nothing over her base, her own updo
        var bare = Avatar3dLookRecord.Read("{\"v\":1}")!;
        Assert.Empty((JArray)bare["parts"]!);
        Assert.Equal("own", (string?)bare["hair"]);
    }

    [Fact]
    public void ARecordTooBigToKeepIsRefused()
    {
        var parts = new JArray(Enumerable.Range(0, 100).Select(i => "part_" + i));
        var rec = Avatar3dLookRecord.Normalize(new JObject { ["v"] = 1, ["parts"] = parts })!;
        Assert.Equal(Avatar3dLookRecord.MaxParts, ((JArray)rec["parts"]!).Count);
        var tints = new JObject();
        for (int i = 0; i < 400; i++) tints["k" + i] = "#000000";
        Assert.Equal(Avatar3dLookRecord.MaxTints, ((JObject)Avatar3dLookRecord.Normalize(new JObject { ["v"] = 1, ["tints"] = tints })!["tints"]!).Count);
        Assert.Null(Avatar3dLookRecord.Read(new string(' ', Avatar3dLookRecord.MaxJsonChars + 1)));
    }

    [Fact]
    public void TheSavedLookRidesTheSettingsFile()
    {
        var s = new AppSettings { Avatar3dLook = Avatar3dLookRecord.ToStored(JObject.Parse(Full))! };
        var back = JsonConvert.DeserializeObject<AppSettings>(JsonConvert.SerializeObject(s))!;
        Assert.Equal(s.Avatar3dLook, back.Avatar3dLook);
        Assert.Equal("monica", (string?)Avatar3dLookRecord.Read(back.Avatar3dLook)!["hair"]);
        Assert.Equal("", new AppSettings { Avatar3dLook = null! }.Avatar3dLook);
    }

    // Mort 2026-12-14, build 1213: "outfit does not save Resting mood, it falls back to Soft Smile every time".
    [Fact]
    public void A_resting_mood_other_than_her_start_mood_is_kept_last_in_the_record()
    {
        var rec = Avatar3dLookRecord.Normalize(JObject.Parse("{\"v\":1,\"mood\":\"smirk\",\"parts\":[\"outfit_pinup_dress\"]}"))!;
        Assert.Equal("smirk", (string?)rec["mood"]);
        Assert.Equal("mood", rec.Properties().Last().Name);   // the room compares a slot with what she wears as text
        Assert.Equal(rec.ToString(Formatting.None), Avatar3dLookRecord.Read(Avatar3dLookRecord.ToStored(rec))!.ToString(Formatting.None));
    }

    [Fact]
    public void Her_start_mood_and_an_unreadable_mood_are_left_out_so_older_records_keep_their_stored_form()
    {
        const string before = "{\"v\":1,\"look\":\"custom\",\"parts\":[],\"hair\":\"own\",\"tints\":{},\"morphs\":{}}";
        Assert.Equal(before, Avatar3dLookRecord.ToStored(JObject.Parse(before)));
        Assert.Equal(before, Avatar3dLookRecord.ToStored(JObject.Parse("{\"v\":1,\"mood\":\"softSmile\"}")));
        Assert.Equal(before, Avatar3dLookRecord.ToStored(JObject.Parse("{\"v\":1,\"mood\":\"not an id!\"}")));
        Assert.Equal(before, Avatar3dLookRecord.ToStored(JObject.Parse("{\"v\":1,\"mood\":7}")));
    }
}
