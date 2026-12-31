using ConditioningControlPanel.Services.Race;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>The Linux race shell's page sits on ccp-race://game, so the asset server's loopback urls are not its own:
/// RaceShellProtocol.ToShell moves every library and Scrolller copy url to WPF's media host (https://ccp.assets), which
/// the shell serves from the run's server (glassroad-shell/main.js), and names that origin in the init caps.</summary>
public class RaceShellMediaTests
{
    private const string Server = "http://127.0.0.1:4567";

    [Fact]
    public void InitNamesTheMediaHostForOwnFilesAndScrolller()
    {
        var init = JObject.Parse("""
            {"type":"init","caps":{"ownMedia":{"library":true,"mediaOrigin":"http://127.0.0.1:4567"},
            "scrolller":{"consent":true,"origin":"device","clips":true},"net":true},"identity":{"displayName":"http://127.0.0.1:4567/ccp.assets/x"}}
            """);
        var shell = RaceShellProtocol.ToShell(init, Server);
        Assert.Equal("https://ccp.assets", (string?)shell["caps"]!["ownMedia"]!["mediaOrigin"]);
        Assert.Equal("https://ccp.assets", (string?)shell["caps"]!["scrolller"]!["mediaOrigin"]);
        Assert.Equal("device", (string?)shell["caps"]!["scrolller"]!["origin"]);
        Assert.True((bool)shell["caps"]!["net"]!);
        // The original frame is untouched (the window's own Posted listeners see the loopback form).
        Assert.Equal(Server, (string?)init["caps"]!["ownMedia"]!["mediaOrigin"]);
        Assert.Null(init["caps"]!["scrolller"]!["mediaOrigin"]);
    }

    [Fact]
    public void ScrolllerOffStaysOffAndNoOtherFrameGainsAnOrigin()
    {
        var off = RaceShellProtocol.ToShell(JObject.Parse("""{"type":"init","caps":{"scrolller":false}}"""), Server);
        Assert.Equal(JTokenType.Boolean, off["caps"]!["scrolller"]!.Type);
        var setting = RaceShellProtocol.ToShell(JObject.Parse("""{"type":"setting","key":"media.remoteConsent","value":true}"""), Server);
        Assert.Equal(3, setting.Count);
    }

    [Fact]
    public void FeedAndLibraryRowsMoveToTheMediaHostAndNothingElse()
    {
        var feed = JObject.Parse("""
            {"type":"scrolller-feed","v":1,"rows":[
            {"url":"http://127.0.0.1:4567/ccp.assets/.temp/race3d-stills/a%20b.jpg","kind":"image"},
            {"url":"http://127.0.0.1:4567/ccp.assets/.temp/race3d-clips/c.mp4","kind":"video"},
            {"url":"http://127.0.0.1:4568/ccp.assets/other-port.jpg","kind":"image"},
            {"url":"http://127.0.0.1:4567/glassroad/boot.js","kind":"image"},
            {"url":"https://images.scrolller.com/x.jpg","kind":"image"}],
            "catalog":[{"id":"hypno","label":"Hypno"}]}
            """);
        var rows = (JArray)RaceShellProtocol.ToShell(feed, Server + "/")["rows"]!;
        Assert.Equal("https://ccp.assets/.temp/race3d-stills/a%20b.jpg", (string?)rows[0]["url"]);
        Assert.Equal("https://ccp.assets/.temp/race3d-clips/c.mp4", (string?)rows[1]["url"]);
        // Another server, a page file and a remote url are not this run's library: the page's own guard refuses them.
        Assert.Equal("http://127.0.0.1:4568/ccp.assets/other-port.jpg", (string?)rows[2]["url"]);
        Assert.Equal("http://127.0.0.1:4567/glassroad/boot.js", (string?)rows[3]["url"]);
        Assert.Equal("https://images.scrolller.com/x.jpg", (string?)rows[4]["url"]);
        var own = RaceShellProtocol.ToShell(JObject.Parse("""{"type":"own-media","v":1,"rows":[{"url":"http://127.0.0.1:4567/ccp.assets/images/me.png","kind":"image"}]}"""), Server);
        Assert.Equal("https://ccp.assets/images/me.png", (string?)own["rows"]![0]!["url"]);

        var folder = RaceShellProtocol.ToShell(JObject.Parse("""
            {"type":"own-media","v":1,"asked":true,"folderName":"ccp media","rows":[
            {"url":"http://127.0.0.1:4567/ccp.race-folder/2/sub/pic%201.jpg","kind":"image"},
            {"url":"http://127.0.0.1:4568/ccp.race-folder/2/other.jpg","kind":"image"}]}
            """), Server);
        Assert.Equal("https://ccp.assets/ccp.race-folder/2/sub/pic%201.jpg", (string?)folder["rows"]![0]!["url"]);
        Assert.Equal("http://127.0.0.1:4568/ccp.race-folder/2/other.jpg", (string?)folder["rows"]![1]!["url"]);

        var atlasAndScrolller = RaceShellProtocol.ToShell(JObject.Parse("""
            {"type":"scrolller-feed","v":1,"rows":[
            {"url":"http://127.0.0.1:4567/ccp.race-scrolller/abc.jpg","kind":"image"},
            {"url":"http://127.0.0.1:4567/ccp.race-atlas/assets/images/me.png?px=256","kind":"image"},
            {"url":"http://127.0.0.1:4567/ccp.race-atlas/folder/2/clip.mp4?px=512","kind":"image"},
            {"url":"http://127.0.0.1:4568/ccp.race-atlas/assets/x.png?px=256","kind":"image"}]}
            """), Server);
        var atlasRows = (JArray)atlasAndScrolller["rows"]!;
        Assert.Equal("https://ccp.assets/ccp.race-scrolller/abc.jpg", (string?)atlasRows[0]["url"]);
        Assert.Equal("https://ccp.assets/ccp.race-atlas/assets/images/me.png?px=256", (string?)atlasRows[1]["url"]);
        Assert.Equal("https://ccp.assets/ccp.race-atlas/folder/2/clip.mp4?px=512", (string?)atlasRows[2]["url"]);
        Assert.Equal("http://127.0.0.1:4568/ccp.race-atlas/assets/x.png?px=256", (string?)atlasRows[3]["url"]);
    }

    [Fact]
    public void GeneralizedMediaAtlasExpoTcFolderAndBackRoomFallbackRewriteCleanly()
    {
        var frame = JObject.Parse("""
            {"type":"media","items":[
            "http://127.0.0.1:4567/ccp.media-atlas/assets/images/a.gif?px=256",
            "http://127.0.0.1:4567/ccp.media-atlas/tc-folder/3/sub/pic.png?px=128",
            "http://127.0.0.1:4567/ccp.expo/manifest.json",
            "http://127.0.0.1:4567/ccp.tc-folder/3/sub/pic.png",
            "http://127.0.0.1:4567/backroom/stations/slot/fallback/gif0.webp",
            "http://127.0.0.1:4568/ccp.media-atlas/assets/other.png?px=256"]}
            """);
        var items = (JArray)RaceShellProtocol.ToShell(frame, Server)["items"]!;
        Assert.Equal("https://ccp.assets/ccp.media-atlas/assets/images/a.gif?px=256", (string?)items[0]);
        Assert.Equal("https://ccp.assets/ccp.media-atlas/tc-folder/3/sub/pic.png?px=128", (string?)items[1]);
        Assert.Equal("https://ccp.assets/ccp.expo/manifest.json", (string?)items[2]);
        Assert.Equal("https://ccp.assets/ccp.tc-folder/3/sub/pic.png", (string?)items[3]);
        Assert.Equal("ccp-race://game/backroom/stations/slot/fallback/gif0.webp", (string?)items[4]);
        Assert.Equal("http://127.0.0.1:4568/ccp.media-atlas/assets/other.png?px=256", (string?)items[5]);
    }

    [Fact]
    public void AllowedGamePagesMatchAllSevenHeavy3dGames()
    {
        foreach (var path in new[]
        {
            "/glassroad/index.html",
            "/dtrh/index.html",
            "/backroom/index.html",
            "/dressing/room/index.html",
            "/piecebypiece/index.html",
            "/prizecounter/index.html",
            "/fuzz/index.html",
        })
        {
            Assert.True(RaceShellProtocol.IsAllowedGamePage(path), path);
        }

        foreach (var bad in new[]
        {
            null, "", "/", "/intake/index.html", "/fyp/index.html", "/dressing/bake/index.html",
            "/dtrh/race.html", "/glassroad/index.html?x=1", "/Glassroad/index.html",
        })
        {
            Assert.False(RaceShellProtocol.IsAllowedGamePage(bad), bad ?? "<null>");
        }
    }

    [Fact]
    public void LaunchFramePreservesLoopbackUrlWhileMediaFramesRewriteBackRoomAssets()
    {
        const string launchUrl = "http://127.0.0.1:4567/backroom/index.html?ccp_t=0123456789ABCDEF0123456789ABCDEF";
        const string relay = "http://127.0.0.1:4600";
        var launch = JObject.Parse($$"""{"type":"launch","url":"{{launchUrl}}","relay":"{{relay}}"}""");
        var shellLaunch = RaceShellProtocol.ToShell(launch, Server);
        Assert.Equal(launchUrl, (string?)shellLaunch["url"]);
        Assert.Equal(relay, (string?)shellLaunch["relay"]);
        Assert.NotSame(launch, shellLaunch);

        var deal = RaceShellProtocol.ToShell(JObject.Parse("""
            {"type":"media-deal","items":[
            "http://127.0.0.1:4567/backroom/stations/slot/fallback/gif0.webp",
            "http://127.0.0.1:4567/ccp.assets/images/a.png"]}
            """), Server);
        Assert.Equal("ccp-race://game/backroom/stations/slot/fallback/gif0.webp", (string?)deal["items"]![0]);
        Assert.Equal("https://ccp.assets/images/a.png", (string?)deal["items"]![1]);

        var own = RaceShellProtocol.ToShell(JObject.Parse("""
            {"type":"own-media","v":1,"rows":[
            {"url":"http://127.0.0.1:4567/backroom/stations/wheel/fallback/a.png","kind":"image"},
            {"url":"http://127.0.0.1:4567/ccp.assets/images/me.png","kind":"image"}]}
            """), Server);
        Assert.Equal("ccp-race://game/backroom/stations/wheel/fallback/a.png", (string?)own["rows"]![0]!["url"]);
        Assert.Equal("https://ccp.assets/images/me.png", (string?)own["rows"]![1]!["url"]);
    }

    [Fact]
    public void TcInitWithoutMediaOriginGetsMediaHostForLibraryAndPickFolder()
    {
        var tcInit = JObject.Parse("""
            {"type":"init","caps":{"ownMedia":{"library":true,"pickFolder":true},"scrolller":{"consent":true,"origin":"device"}}}
            """);
        var shell = RaceShellProtocol.ToShell(tcInit, Server);
        Assert.Equal("https://ccp.assets", (string?)shell["caps"]!["ownMedia"]!["mediaOrigin"]);
        Assert.Equal("https://ccp.assets", (string?)shell["caps"]!["scrolller"]!["mediaOrigin"]);
        Assert.Null(tcInit["caps"]!["ownMedia"]!["mediaOrigin"]);
        Assert.Null(tcInit["caps"]!["scrolller"]!["mediaOrigin"]);
    }
}
