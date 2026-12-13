using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Content;
using ConditioningControlPanel.Services.Tc;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>The one seam the Core move added to TcHostRules: the library cap's shape lives here (the WPF head's
/// TcOwnMediaRules.Cap returns it), and a head that cannot answer <c>own-media-list</c> leaves it out.</summary>
public class TcHostRulesCoreTests
{
    [Fact]
    public void Init_offers_the_library_by_default_as_WPF_did()
    {
        var own = (JObject)TcHostRules.InitFrame("en", MotionLevel.Full, false, null, TcRules.Caps("small", false))["caps"]!["ownMedia"]!;
        Assert.True((bool)own["library"]!);
        Assert.Equal("https://ccp.assets", (string?)own["mediaOrigin"]);
        Assert.Null(own["folder"]);
        Assert.True(JToken.DeepEquals(own, TcHostRules.OwnMediaCap()));
    }

    [Fact]
    public void A_head_without_the_library_leaves_the_cap_out()
    {
        var caps = (JObject)TcHostRules.InitFrame("en", MotionLevel.Full, false, null, TcRules.Caps("full", false), ownMedia: false)["caps"]!;
        Assert.Null(caps["ownMedia"]);
        Assert.Equal("full", (string?)caps["edition"]);
    }

    [Fact]
    public void Library_rows_take_the_heads_url_and_keep_the_containment_rule()
    {
        var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ccp-tc-own-core", "assets");
        var sources = new[]
        {
            new TcOwnMediaRules.Source(System.IO.Path.Combine(root, "images", "a b.jpg"), false),
            new TcOwnMediaRules.Source(System.IO.Path.Combine(root, "..", "out.jpg"), false),
        };
        var rows = TcOwnMediaRules.Rows(sources, root, _ => false, _ => new TcOwnMediaRules.Stat(1, 1), new System.Random(1),
            rel => "http://127.0.0.1:1/ccp.assets/" + rel);
        var row = Assert.Single(rows);
        Assert.Equal("http://127.0.0.1:1/ccp.assets/images/a b.jpg", (string?)row["url"]);
        Assert.Equal("https://ccp.assets/images/a%20b.jpg",
            (string?)Assert.Single(TcOwnMediaRules.Rows(sources, root, _ => false, _ => new TcOwnMediaRules.Stat(1, 1), new System.Random(1)))["url"]);
    }

    /// <summary>WPF MediaHostTests (01d2e8489e): both bases online, an empty <c>media</c> cap in Offline Mode.</summary>
    [Fact]
    public void Tc_gets_both_bases_online_and_an_empty_media_cap_offline()
    {
        var online = (JObject)TcHostRules.InitFrame("en", MotionLevel.Full, false, null, TcRules.Caps("full", false))["caps"]!["media"]!;
        Assert.Equal(MediaHost.TcLofi, (string?)online["lofi"]);
        Assert.Equal(MediaHost.TcPodcast, (string?)online["podcast"]);
        Assert.StartsWith("https://", MediaHost.TcLofi);
        var offline = (JObject)TcHostRules.InitFrame("en", MotionLevel.Full, false, null, TcRules.Caps("full", false), offlineMode: true)["caps"]!["media"]!;
        Assert.Empty(offline.Properties());
    }

    [Fact]
    public void Each_call_builds_a_fresh_cap()
        => Assert.NotSame(TcHostRules.OwnMediaCap(), TcHostRules.OwnMediaCap());

    [Fact]
    public void Init_omits_lighter_oggAudio_and_shmCompositor_when_null()
    {
        var caps = (JObject)TcHostRules.InitFrame("en", MotionLevel.Full, false, null, TcRules.Caps("full", false))["caps"]!;
        Assert.Null(caps["lighter"]);
        Assert.Null(caps["oggAudio"]);
        Assert.Null(caps["shmCompositor"]);
    }

    [Theory]
    [InlineData(false, false, null)]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    public void Init_emits_optional_lighter_oggAudio_and_shmCompositor_when_provided(bool lighter, bool oggAudio, bool? shmCompositor)
    {
        var caps = (JObject)TcHostRules.InitFrame("en", MotionLevel.Full, false, null, TcRules.Caps("full", false),
            lighter: lighter, oggAudio: oggAudio, shmCompositor: shmCompositor)["caps"]!;
        Assert.Equal(lighter, (bool)caps["lighter"]!);
        Assert.Equal(oggAudio, (bool)caps["oggAudio"]!);
        if (shmCompositor is { } expectedShm)
            Assert.Equal(expectedShm, (bool)caps["shmCompositor"]!);
        else
            Assert.Null(caps["shmCompositor"]);
    }
}
