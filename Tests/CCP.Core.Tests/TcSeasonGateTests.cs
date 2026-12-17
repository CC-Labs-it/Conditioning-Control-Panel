using System;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Radio;
using ConditioningControlPanel.Services.Tc;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>7.4.10: the T&amp;C Christmas switch from the radio manifest. Contract: <c>"tc": {"christmas": "off"|"on"}</c>
/// becomes <c>init.caps.season</c> = <c>"off"</c> or <c>"christmas"</c>; anything else leaves the key out.</summary>
public sealed class TcSeasonGateTests
{
    [Theory]
    [InlineData("{\"tc\":{\"christmas\":\"off\"}}", TcChristmas.Off)]
    [InlineData("{\"tc\":{\"christmas\":\"on\"}}", TcChristmas.On)]
    [InlineData("{\"winter\":{\"on\":true},\"tc\":{\"christmas\":\"on\"},\"tracks\":[]}", TcChristmas.On)]
    [InlineData("{\"tracks\":[]}", TcChristmas.Unset)]
    [InlineData("{}", TcChristmas.Unset)]
    public void The_block_reads_in_three_states(string json, TcChristmas want)
        => Assert.Equal(want, RadioCatalog.ParseTcChristmas(json));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{broken")]
    [InlineData("<html>502</html>")]
    [InlineData("[]")]
    [InlineData("\"tc\"")]
    [InlineData("{\"tc\":\"off\"}")]
    [InlineData("{\"tc\":[\"off\"]}")]
    [InlineData("{\"tc\":null}")]
    [InlineData("{\"tc\":{}}")]
    [InlineData("{\"tc\":{\"christmas\":true}}")]
    [InlineData("{\"tc\":{\"christmas\":false}}")]
    [InlineData("{\"tc\":{\"christmas\":1}}")]
    [InlineData("{\"tc\":{\"christmas\":null}}")]
    [InlineData("{\"tc\":{\"christmas\":\"OFF\"}}")]
    [InlineData("{\"tc\":{\"christmas\":\" on\"}}")]
    [InlineData("{\"tc\":{\"christmas\":\"christmas\"}}")]
    [InlineData("{\"tc\":{\"season\":\"off\"}}")]
    [InlineData("{\"TC\":{\"christmas\":\"off\"}}")]
    [InlineData("{\"christmas\":\"off\"}")]
    public void Junk_shapes_read_as_unset_and_never_throw(string? json)
        => Assert.Equal(TcChristmas.Unset, RadioCatalog.ParseTcChristmas(json));

    [Fact]
    public void The_winter_block_reads_the_same_with_a_tc_block_beside_it()
    {
        const string winter = "\"winter\":{\"on\":false,\"from\":\"2026-12-01\",\"to\":\"2027-01-06\"}";
        var plain = RadioCatalog.ParseManifest("{" + winter + "}").Winter;
        foreach (var tc in new[] { "{\"christmas\":\"on\"}", "{\"christmas\":\"off\"}", "\"junk\"" })
        {
            var with = RadioCatalog.ParseManifest("{" + winter + ",\"tc\":" + tc + "}").Winter;
            Assert.Equal(plain, with);
        }
        Assert.False(plain!.On);
        Assert.Null(RadioCatalog.ParseManifest("{\"tc\":{\"christmas\":\"off\"}}").Winter);
    }

    [Fact]
    public void The_gate_defaults_unset_holds_each_word_and_maps_the_wire_strings()
    {
        Assert.Null(TcSeasonGate.CapFor(TcChristmas.Unset));
        Assert.Equal("off", TcSeasonGate.CapFor(TcChristmas.Off));
        Assert.Equal("christmas", TcSeasonGate.CapFor(TcChristmas.On));
        Assert.Null(TcSeasonGate.CapFor((TcChristmas)7));

        var saved = TcSeasonGate.Server;
        try
        {
            TcSeasonGate.SetServer(TcChristmas.On);
            Assert.Equal(TcChristmas.On, TcSeasonGate.Server);
            Assert.Equal("christmas", TcSeasonGate.Cap);
            TcSeasonGate.SetServer(TcChristmas.Off);
            Assert.Equal("off", TcSeasonGate.Cap);
            TcSeasonGate.SetServer((TcChristmas)7);   // an unknown value is unset
            Assert.Equal(TcChristmas.Unset, TcSeasonGate.Server);
            Assert.Null(TcSeasonGate.Cap);
        }
        finally { TcSeasonGate.SetServer(saved); }
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("off", "off")]
    [InlineData("christmas", "christmas")]
    [InlineData("on", null)]
    [InlineData("", null)]
    [InlineData("Christmas", null)]
    public void Init_carries_season_only_with_the_exact_wire_strings(string? season, string? want)
    {
        var caps = (JObject)TcHostRules.InitFrame("en", MotionLevel.Full, false, null, TcRules.Caps("full", false), season: season)["caps"]!;
        if (want == null) Assert.False(caps.ContainsKey("season"));
        else Assert.Equal(want, (string?)caps["season"]);
        Assert.Equal("full", (string?)caps["edition"]);   // the v2 fields are untouched
    }

    [Fact]
    public void Init_without_the_argument_leaves_season_out()
    {
        var caps = (JObject)TcHostRules.InitFrame("en", MotionLevel.Full, false, null, TcRules.Caps("small", false))["caps"]!;
        Assert.False(caps.ContainsKey("season"));
    }
}
