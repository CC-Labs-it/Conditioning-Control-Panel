using System;
using System.Linq;
using ConditioningControlPanel.Services.Glassroad;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests;

public class GlassroadPicturesTests
{
    [Theory]
    [InlineData(true, "online", false, false, false)]
    [InlineData(null, "online", false, false, false)]
    [InlineData(true, "online", true, true, false)]
    [InlineData(null, "online", true, false, true)]
    [InlineData(null, "LOCAL", true, false, false)]
    [InlineData(null, null, true, false, false)]
    [InlineData(true, "local", true, false, true)]
    [InlineData(false, "online", true, false, false)]
    public void Gate(bool? own, string? source, bool consent, bool offline, bool expected)
        => Assert.Equal(expected, GlassroadPictures.On(own, source, consent, offline, hostOffersRemote: true));

    /// <summary>B2 (owner 2026-10-29) held Scrolller back until the Linux race view had its own gate; the owner's call of
    /// 2026-11-11 wants it there once it has. A gated Linux view offers it as WPF does; an ungated one never, whatever
    /// the settings say.</summary>
    [Fact]
    public void LinuxHostOffersRemotePicturesOnlyBehindItsViewGate()
    {
        Assert.True(GlassroadPictures.HostOffersRemote(linuxHost: true, linuxViewGated: true));
        Assert.False(GlassroadPictures.HostOffersRemote(linuxHost: true, linuxViewGated: false));
        Assert.True(GlassroadPictures.HostOffersRemote(linuxHost: false, linuxViewGated: false));
        Assert.True(GlassroadPictures.HostOffersRemote(linuxHost: false, linuxViewGated: true));
        // The strongest Windows yes (own press, app consent, online source) stays no on a host that offers nothing.
        Assert.False(GlassroadPictures.On(true, "online", true, false, hostOffersRemote: false));
        Assert.False(GlassroadPictures.On(null, "online", true, false, hostOffersRemote: false));
        Assert.True(GlassroadPictures.On(true, "online", true, false, hostOffersRemote: true));
    }

    [Fact]
    public void FeedWrapsBoundsAndLabelsStills()
    {
        var urls = Enumerable.Range(0, 20).Select(i => $"https://example.test/{i}.jpg").ToArray();
        var feed = GlassroadPictures.Feed(urls, 16, new[] { ("hypno", "Hypno") });
        var rows = (JArray)feed["rows"]!;
        Assert.Equal(12, rows.Count);
        Assert.Equal(urls[16], (string?)rows[0]["url"]);
        Assert.Equal(urls[7], (string?)rows[11]["url"]);
        Assert.Equal(12, rows.Select(r => (string?)r["url"]).Distinct().Count());
        Assert.All(rows, r => Assert.Equal("image", (string?)r["kind"]));
        Assert.Equal("hypno", (string?)feed["catalog"]![0]!["id"]);
        Assert.Equal(new[] { "b", "a" }, ((JArray)GlassroadPictures.Feed(new[] { "a", "b" }, -1, Array.Empty<(string, string)>())["rows"]!).Select(r => (string?)r["url"]));
        Assert.Empty((JArray)GlassroadPictures.Feed(Array.Empty<string>(), 3, Array.Empty<(string, string)>())["rows"]!);
    }

    [Fact]
    public void FeedPlacesClipsFirstAndWrapsAtHalfStep()
    {
        var stills = Enumerable.Range(0, 20).Select(i => $"http://127.0.0.1:9/ccp.assets/.temp/{i}.jpg").ToArray();
        var clips = Enumerable.Range(0, 12).Select(i => $"http://127.0.0.1:9/ccp.assets/.temp/{i}.mp4").ToArray();

        var rows = (JArray)GlassroadPictures.Feed(stills, 6, Array.Empty<(string, string)>(), clips)["rows"]!;
        Assert.Equal(GlassroadPictures.Rows, rows.Count);
        Assert.Equal(GlassroadPictures.Rows / 2, rows.Count(r => (string?)r["kind"] == "video"));
        Assert.Equal(GlassroadPictures.Rows / 2, rows.Count(r => (string?)r["kind"] == "image"));
        Assert.Equal(clips[3], (string?)rows[0]["url"]);
        Assert.Equal("video", (string?)rows[0]["kind"]);
        Assert.Equal(stills[6], (string?)rows[6]["url"]);
        Assert.Equal("image", (string?)rows[6]["kind"]);
        Assert.Equal(rows.Count, rows.Select(r => (string?)r["url"]).Distinct().Count());

        var few = (JArray)GlassroadPictures.Feed(stills, 0, Array.Empty<(string, string)>(), new[] { clips[0] })["rows"]!;
        Assert.Equal(GlassroadPictures.Rows, few.Count);
        Assert.Single(few, r => (string?)r["kind"] == "video");
        Assert.Equal(GlassroadPictures.Rows - 1, few.Count(r => (string?)r["kind"] == "image"));

        var onlyClips = (JArray)GlassroadPictures.Feed(Array.Empty<string>(), 0, Array.Empty<(string, string)>(), clips)["rows"]!;
        Assert.Equal(GlassroadPictures.Rows, onlyClips.Count);
        Assert.All(onlyClips, r => Assert.Equal("video", (string?)r["kind"]));

        var wrappedNeg = (JArray)GlassroadPictures.Feed(Array.Empty<string>(), -2, Array.Empty<(string, string)>(), new[] { "c0", "c1" })["rows"]!;
        Assert.Equal(new[] { "c1", "c0" }, wrappedNeg.Select(r => (string?)r["url"]));
    }
}
