using ConditioningControlPanel.Services.Companion;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>The name a look of the 3D companion is baked and kept under (owner pick 2026-12-10, "local bake on close").</summary>
public class Avatar3dLookHashTests
{
    private const string Look =
        "{\"v\":1,\"look\":\"custom\",\"parts\":[\"outfit_pinup_heels\",\"w:choker_evie\"],\"hair\":\"monica\"," +
        "\"tints\":{\"hair\":\"#2b1a12\",\"eyes\":\"#4a7bd0\"},\"morphs\":{\"Body_Athletic\":0.4,\"Face_Smile\":0.2}}";

    [Fact]
    public void ALookHasOneWellFormedName()
    {
        var name = Avatar3dLookHash.Of(Look);
        Assert.True(Avatar3dLookHash.IsWellFormed(name));
        Assert.Equal(Avatar3dLookHash.Length, name!.Length);
        Assert.Equal(name, Avatar3dLookHash.Of(Look));
    }

    [Fact]
    public void KeyOrderAndTheStoredFormDoNotChangeTheName()
    {
        const string Shuffled =
            "{\"morphs\":{\"Face_Smile\":0.2,\"Body_Athletic\":0.4},\"tints\":{\"eyes\":\"#4A7BD0\",\"hair\":\"#2B1A12\"}," +
            "\"hair\":\"monica\",\"parts\":[\"outfit_pinup_heels\",\"w:choker_evie\"],\"look\":\"custom\",\"v\":1}";
        Assert.Equal(Avatar3dLookHash.Of(Look), Avatar3dLookHash.Of(Shuffled));
        Assert.Equal(Avatar3dLookHash.Of(Look), Avatar3dLookHash.Of(JObject.Parse(Look)));
        // a zero shape is not kept by the record, so it names the same look
        Assert.Equal(Avatar3dLookHash.Of(Look), Avatar3dLookHash.Of(Look.Replace("\"Face_Smile\":0.2", "\"Face_Smile\":0.2,\"Body_Hips\":0")));
    }

    [Fact]
    public void AnyRealChangeNamesAnotherLook()
    {
        var name = Avatar3dLookHash.Of(Look);
        Assert.NotEqual(name, Avatar3dLookHash.Of(Look.Replace("monica", "own")));
        Assert.NotEqual(name, Avatar3dLookHash.Of(Look.Replace("#4a7bd0", "#4a7bd1")));
        Assert.NotEqual(name, Avatar3dLookHash.Of(Look.Replace("0.4", "0.41")));
        // the parts list keeps its order: the record's own data
        Assert.NotEqual(name, Avatar3dLookHash.Of(Look.Replace("[\"outfit_pinup_heels\",\"w:choker_evie\"]", "[\"w:choker_evie\",\"outfit_pinup_heels\"]")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("{\"v\":2,\"look\":\"pinup\"}")]
    [InlineData("[1,2]")]
    public void NoRecordIsHerStartLookAndHasNoName(string? stored)
    {
        Assert.Null(Avatar3dLookHash.Of(stored));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("0123456789abcdef0123456789abcdef", true)]
    [InlineData("0123456789ABCDEF0123456789abcdef", false)]
    [InlineData("0123456789abcdef0123456789abcde", false)]
    [InlineData("../3456789abcdef0123456789abcdef", false)]
    public void OnlyItsOwnShapeIsWellFormed(string? hash, bool ok) => Assert.Equal(ok, Avatar3dLookHash.IsWellFormed(hash));
}
